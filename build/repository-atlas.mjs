// Build the browsable source index without an SDK restore or a running copy of Stream Studio.
import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { posix as path } from 'node:path';

const check = process.argv.includes('--check');
const output = 'docs/atlas';
const files = execFileSync('git', ['ls-files', '-z'], { encoding: 'utf8' }).split('\0')
  .filter(file => file && !file.startsWith(`${output}/`));
const groups = new Map();
const pages = new Map();

const notes = {
  'PULL_REQUEST_TEMPLATE.md': 'Checklist for explaining a change and supplying validation and screenshots for review.',
  'ReelForgeEntry.ts': 'Loads the editor entry point and the Stream Studio bridge in the bundled video editor.',
  'app.css': 'Shared styles loaded by the desktop HTML host, alongside scoped component styles.',
  'shell.js': 'Connects browser events such as file drops to the native WebView host.',
  'overlay-renderer.js': 'Shared browser renderer for on-stream overlays and their in-app previews.',
  'overlay.css': 'Styles the overlay in both the broadcast browser source and the app preview.',
  'azure-cloud-library.ps1': 'Provisions the optional cloud library in the operator’s Azure subscription.',
  'github-security.ps1': 'Checks and configures repository security settings; intended for the repository owner.',
  'install-latest.ps1': 'Downloads, verifies and installs a published Stream Studio release for the current Windows user.',
  'make-icon.ps1': 'Generates the Windows app and tray icon assets.',
  'package.ps1': 'Publishes and packages the desktop app and engine as a Windows installer and portable archive.',
  'reelforge.ps1': 'Prepares the pinned ReelForge editor and builds the assets bundled with Stream Studio.',
  '.editorconfig': 'Editor formatting and style suggestions shared across the solution.',
  '.gitignore': 'Names and paths Git should leave out of the working tree index.',
  CODEOWNERS: 'Maps repository paths to reviewers.',
  LICENSE: 'Full license text for Stream Studio.',
  'Directory.Build.props': 'Shared build settings, product version and dependency-audit policy.',
  'Directory.Packages.props': 'Central versions for NuGet dependencies across projects.',
  'NuGet.Config': 'Configures the package sources used by restore.',
  'global.json': 'Selects the solution test runner.',
  'dotnet-tools.json': 'Pins command-line tools restored by dotnet tool restore.',
  'dependabot.yml': 'Dependency update schedules and package ecosystems.',
  'config.yml': 'Configures the GitHub issue chooser.',
  'host.json': 'Runtime configuration for the Azure Functions host.',
  'launchSettings.json': 'Local launch profile for the webhook project.',
  'app.manifest': 'Windows process manifest; read alongside the owning project file.',
  'StreamStudio.ico': 'Primary Windows app icon; used by the app project and shell.',
  'StreamStudio-live.ico': 'Tray icon for the live state.',
  'StreamStudio-problem.ico': 'Tray icon for a problem state.',
  'face_detection_short_range.onnx': 'Embedded detector used to locate a face before landmark estimation.',
  'face_landmarker_Nx3x256x256.onnx': 'Embedded landmark model used by the makeup effect.',
  'platform-twitch.svg': 'Twitch platform artwork for the overlay renderer.',
  'libobs-32.2.2-layout.txt': 'Reference native layout data for checking the managed libobs bindings.',
  'obsconfig.h': 'Build configuration header for the native layout check.',
  'layout-check.c': 'Native probe for libobs layout information used by engine tests.',
  'repository-atlas.mjs': 'Builds these pages from tracked files; --check detects stale output.',
  'overlay-boot.js': 'Starts the browser-source renderer and connects it to the overlay feed.',
  'index.html': 'HTML host page for the desktop Blazor UI.',
  'spike.html': 'Development page for the engine spike; not published with the installer.',
};

function decodeXmlEntities(text) {
  const named = { amp: '&', lt: '<', gt: '>', apos: "'", quot: '"' };
  return text.replace(/&(amp|lt|gt|apos|quot|#\d+|#x[\da-fA-F]+);/g, (match, entity) => {
    if (entity[0] !== '#') return named[entity];
    const point = entity[1] === 'x' ? parseInt(entity.slice(2), 16) : Number(entity.slice(1));
    const valid = [9, 10, 13].includes(point) || (point >= 0x20 && point <= 0xd7ff)
      || (point >= 0xe000 && point <= 0xfffd) || (point >= 0x10000 && point <= 0x10ffff);
    return valid ? String.fromCodePoint(point) : match;
  });
}

function excerpt(text, { xml = false } = {}) {
  const content = text.replace(/^\s*\/\/\/? ?/gm, '').replace(/<(?:see|paramref|typeparamref)\s+(?:cref|name)="([^"]+)"\s*\/>/g, '$1')
    .replace(/<\/?(?:c|para|code)>/g, ' ');
  const cleaned = (xml ? decodeXmlEntities(content) : content).replace(/\s+/g, ' ').trim();
  if (cleaned.length <= 280) return cleaned;
  const end = cleaned.slice(0, 280).lastIndexOf('. ');
  return end > 50 ? cleaned.slice(0, end + 1) : cleaned.slice(0, 277).replace(/\s+\S*$/, '') + '...';
}

function describe(file) {
  const name = path.basename(file);
  if (Object.hasOwn(notes, name)) return notes[name];
  const text = readFileSync(file, 'utf8').replace(/\r\n/g, '\n');
  if (file.endsWith('.cs')) {
    const types = [...text.matchAll(/^(?:(?:public|internal|private|sealed|abstract|static|unsafe|partial|readonly|ref|file|new)\s+)*(?:class|interface|enum|struct|record(?:\s+(?:class|struct))?)\s+(\w+)/gm)];
    const primary = types.find(type => type[1] === name.split('.')[0]) ?? types[0];
    const examples = [...new Set([...text.matchAll(/^    (?:public|internal|protected|private) (?:[\w?.<>,[\] *]+? )(\w+)(?:<[\w, ]+>)?\(/gm)].map(m => m[1]))].slice(0, 3);
    const symbols = types.length ? `Declares ${[...new Set(types.map(m => m[1]))].join(', ')}.` : '';
    const before = primary ? text.slice(0, primary.index) : '';
    const docs = before.match(/(?:^\/\/\/[^\n]*\n)+(?:^\[[^\n]*\]\n)*(?![\s\S])/m)?.[0];
    const summary = docs?.match(/<summary>([\s\S]*?)<\/summary>/)?.[1];
    if (name === 'Program.cs' && text.includes('FunctionsApplication.CreateBuilder')) return `Starts the Azure Functions host and registers its services. ${symbols}`.trim();
    if (summary) return `${excerpt(summary, { xml: true })} ${symbols}`;
    if (examples.length) return `${symbols} Methods to explore: ${examples.join(', ')}.`.trim();
    if (symbols) return symbols;
    return excerpt(text.match(/^\/\/([^\n]+)/m)?.[1] ?? text.split('\n').find(line => line.trim()) ?? 'C# source.');
  }
  if (file.endsWith('.razor.css')) return `Scoped styles for ${name.slice(0, -4)}. ${excerpt(text.match(/^\/\*([\s\S]*?)\*\//)?.[1] ?? '')}`.trim();
  if (file.endsWith('.razor')) {
    const comment = text.match(/@\*([\s\S]*?)\*@/)?.[1];
    const route = text.match(/^@page "([^"]+)"/m)?.[1];
    const services = [...text.matchAll(/^@inject (\S+)/gm)].map(m => m[1]);
    return [route ? `Page at ${route}.` : 'Blazor component or shared Razor directives.', comment && excerpt(comment),
      services.length && `Uses ${services.join(', ')}.`].filter(Boolean).join(' ');
  }
  if (file.endsWith('.csproj')) {
    const refs = [...text.matchAll(/<ProjectReference Include="([^"]+)"/g)].map(m => m[1].split('\\').at(-1));
    return `Build definition for ${name.slice(0, -7)}.${refs.length ? ` References: ${refs.join(', ')}.` : ''}`;
  }
  if (file.endsWith('.xaml')) return `WPF ${text.match(/<(\w+)/)?.[1] ?? 'markup'} for ${name.slice(0, -5)}; defines native resources or visual structure.`;
  if (file.endsWith('.md')) return text.match(/^# (.+)$/m)?.[1] ?? 'Design record; see the target and decisions in the file.';
  if (file.endsWith('.slnx')) return 'Solution manifest: lists projects opened and built together.';
  if (file.endsWith('.schema.json')) return `JSON Schema: ${JSON.parse(text).title ?? name}; defines permitted fields and validation rules.`;
  if (file.endsWith('.fixture.json')) return 'Example creator-library revision for contract validation.';
  if (file.endsWith('.yml')) return `GitHub ${file.includes('/workflows/') ? 'workflow' : 'issue form'}: ${text.match(/^name: (.+)$/m)?.[1] ?? name}.`;
  const header = text.trimStart().match(/^(?:\/\*([\s\S]*?)\*\/|((?:\/\/[^\n]*\n)+)|((?:#[^\n]*\n)+))/);
  if (header) return excerpt(header[1] ?? header[2] ?? header[3]);
  const entries = [...text.matchAll(/^(?:export (?:default )?)?(?:async )?function (\w+)|^\s*test\(['"]([^'"\n]+)|^function ([\w-]+)/gm)]
    .slice(0, 3).map(m => m[1] ?? m[2] ?? m[3]);
  return entries.length ? `Start with: ${entries.join('; ')}.` : `See ${name} in ${path.dirname(file)}.`;
}

function escapeText(text) {
  return text.replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;')
    .replace(/[\\`*_[\]|]/g, '\\$&');
}

for (const file of files) {
  const [area, project] = file.split('/');
  const group = area === 'src' || area === 'tests' ? `${area}/${project}` : 'Repository';
  if (!groups.has(group)) groups.set(group, []);
  groups.get(group).push(file);
}

const index = ['# File-by-file atlas', '', '[Start with the diagrams and reading instructions](../repository-guide.md).',
  '', 'Each page lists tracked files by folder. Notes come from source summaries, declarations, operations, test names, and asset descriptions. They are reading aids, not a complete API reference. Generated atlas pages are not indexed.', ''];
for (const [group, paths] of groups) {
  const page = group.replace('/', '-') + '.md';
  index.push(`- [${group}](${page}) (${paths.length} files)`);
  const rows = [`# ${group}`, '', '[All projects](README.md) · [Reading guide](../repository-guide.md)', ''];
  const folders = Map.groupBy(paths, file => path.dirname(file));
  for (const [folder, members] of folders) {
    rows.push(`## ${folder === '.' ? 'Repository root' : folder}`, '', '| File | How to read it |', '|---|---|');
    for (const file of members) {
      const link = '../../' + file.split('/').map(encodeURIComponent).join('/');
      rows.push(`| [${path.basename(file)}](${link}) | ${escapeText(describe(file))} |`);
    }
    rows.push('');
  }
  pages.set(page, rows.join('\n'));
}
pages.set('README.md', index.join('\n') + '\n');
if (!check) mkdirSync(output, { recursive: true });
for (const [page, content] of pages) {
  const dest = `${output}/${page}`;
  try {
    if (readFileSync(dest, 'utf8').replace(/\r\n/g, '\n') === content) continue;
  } catch (error) {
    if (error.code !== 'ENOENT') throw error;
  }
  if (check) throw new Error(`Missing or outdated: ${dest}. Run node build/repository-atlas.mjs.`);
  writeFileSync(dest, content);
}
for (const entry of readdirSync(output)) {
  if (!pages.has(entry)) throw new Error(`Unexpected atlas file: ${output}/${entry}. Review and remove obsolete pages.`);
}
console.log(`${files.length} tracked files in ${groups.size} groups.`);

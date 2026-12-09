import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { delimiter, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../../', import.meta.url));
const script = join(root, 'build', 'install-latest.ps1');
const workflowPath = join(root, '.github', 'workflows', 'install-latest.yml');

function fixture({
  expectedHash,
  metadata = {}
} = {}) {
  const directory = mkdtempSync(join(tmpdir(), 'streamstudio-install-test-'));
  const assets = join(directory, 'assets');
  const bin = join(directory, 'bin');
  const runnerTemp = join(directory, 'runner-temp');
  mkdirSync(assets);
  mkdirSync(bin);
  mkdirSync(runnerTemp);

  const installer = Buffer.from('a verified installer fixture');
  const hash = createHash('sha256').update(installer).digest('hex');
  writeFileSync(join(assets, 'StreamStudio-win-Setup.exe'), installer);
  writeFileSync(join(assets, 'SHA256SUMS.txt'), `${expectedHash ?? hash}  StreamStudio-win-Setup.exe\n`);

  const release = {
    tagName: 'v1.2.3',
    isDraft: false,
    isPrerelease: false,
    publishedAt: '2026-01-01T00:00:00Z',
    assets: [
      { name: 'StreamStudio-win-Setup.exe' },
      { name: 'SHA256SUMS.txt' }
    ],
    ...metadata
  };
  writeFileSync(join(directory, 'release.json'), JSON.stringify(release));
  writeFileSync(join(bin, 'gh.cmd'), [
    '@echo off',
    'pwsh -NoProfile -NonInteractive -File "%~dp0fake-gh.ps1" %*',
    'exit /b %errorlevel%'
  ].join('\r\n'));
  writeFileSync(join(bin, 'fake-gh.ps1'), String.raw`
$command = @($args)
[IO.File]::AppendAllText($env:FAKE_GH_LOG, (($command | ConvertTo-Json -Compress) + [Environment]::NewLine))

if ($command[0] -eq 'release' -and $command[1] -eq 'view') {
    Get-Content -Raw -LiteralPath $env:FAKE_GH_METADATA
    exit 0
}

if ($command[0] -eq 'release' -and $command[1] -eq 'download') {
    $directoryIndex = [Array]::IndexOf($command, '--dir')
    if ($directoryIndex -lt 0) { exit 10 }
    $destination = $command[$directoryIndex + 1]
    Copy-Item (Join-Path $env:FAKE_GH_ASSETS 'StreamStudio-win-Setup.exe') $destination
    Copy-Item (Join-Path $env:FAKE_GH_ASSETS 'SHA256SUMS.txt') $destination
    exit 0
}

if ($command[0] -eq 'attestation' -and $command[1] -eq 'verify') {
    if ($env:FAKE_GH_ATTESTATION_FAIL -eq '1') {
        [Console]::Error.WriteLine('attestation fixture rejected')
        exit 1
    }
    Write-Output 'verified provenance'
    exit 0
}

[Console]::Error.WriteLine('unexpected gh command')
exit 11
`);

  const run = (extraEnv = {}) => spawnSync('pwsh', [
    '-NoProfile',
    '-NonInteractive',
    '-File',
    script,
    '-Repository',
    'example/StreamStudio',
    '-Release',
    'latest',
    '-Force',
    '-WhatIf'
  ], {
    cwd: root,
    encoding: 'utf8',
    env: {
      ...process.env,
      PATH: `${bin}${delimiter}${process.env.PATH ?? ''}`,
      RUNNER_TEMP: runnerTemp,
      FAKE_GH_ASSETS: assets,
      FAKE_GH_ATTESTATION_FAIL: '0',
      FAKE_GH_LOG: join(directory, 'gh.log'),
      FAKE_GH_METADATA: join(directory, 'release.json'),
      ...extraEnv
    }
  });

  return {
    directory,
    runnerTemp,
    run,
    commands: () => readFileSync(join(directory, 'gh.log'), 'utf8')
      .trim()
      .split(/\r?\n/)
      .filter(Boolean)
      .map(line => JSON.parse(line))
  };
}

test('the installer verifies the release and attestation before the dry run', () => {
  const setup = fixture();
  try {
    const result = setup.run();
    assert.equal(result.status, 0, result.stderr + result.stdout);
    assert.match(result.stdout, /SHA-256 verified/);
    assert.match(result.stdout, /GitHub build attestation verified/);
    assert.match(result.stdout, /What if:/);

    const attestation = setup.commands().find(command => command[0] === 'attestation');
    assert.ok(attestation);
    assert.ok(attestation.includes('--signer-workflow'));
    assert.ok(attestation.includes('github.com/example/StreamStudio/.github/workflows/release.yml'));
    assert.ok(attestation.includes('--source-ref'));
    assert.ok(attestation.includes('refs/heads/main'));
    assert.ok(attestation.includes('--deny-self-hosted-runners'));
    assert.deepEqual(readdirSync(setup.runnerTemp), []);
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('a wrong release checksum stops before attestation or installation', () => {
  const setup = fixture({ expectedHash: '0'.repeat(64) });
  try {
    const result = setup.run();
    assert.notEqual(result.status, 0);
    assert.match(result.stderr + result.stdout, /SHA-256 verification failed/);
    assert.equal(setup.commands().some(command => command[0] === 'attestation'), false);
    assert.doesNotMatch(result.stdout, /What if:/);
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('a rejected build attestation stops before installation', () => {
  const setup = fixture();
  try {
    const result = setup.run({ FAKE_GH_ATTESTATION_FAIL: '1' });
    assert.notEqual(result.status, 0);
    assert.match(result.stderr + result.stdout, /GitHub attestation verification failed/);
    assert.doesNotMatch(result.stdout, /What if:/);
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('the workflow only installs on an approved dedicated runner from main', () => {
  const workflow = readFileSync(workflowPath, 'utf8').replace(/\r\n/g, '\n');

  assert.match(workflow, /^on:\n  workflow_dispatch:/m);
  assert.doesNotMatch(workflow, /^\s+(push|pull_request|schedule):/m);
  assert.match(workflow, /if: github\.ref == 'refs\/heads\/main'/);
  assert.match(workflow, /runs-on: \[self-hosted, Windows, X64, streamstudio-deploy\]/);
  assert.match(workflow, /environment: streamstudio-deploy/);
  assert.match(workflow, /permissions:\n      contents: read\n      attestations: read/);
  assert.match(workflow, /persist-credentials: false/);
  assert.match(workflow, /uses: actions\/checkout@[0-9a-f]{40}/);
});

import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import {
  copyFileSync,
  existsSync,
  mkdtempSync,
  mkdirSync,
  readFileSync,
  readdirSync,
  rmSync,
  writeFileSync
} from 'node:fs';
import { tmpdir } from 'node:os';
import { delimiter, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../../', import.meta.url));
const script = join(root, 'build', 'install-latest.ps1');
const workflowPath = join(root, '.github', 'workflows', 'install-latest.yml');
const fixtureCommit = '1234567890abcdef1234567890abcdef12345678';

function productVersion(executable) {
  const result = spawnSync('pwsh', [
    '-NoProfile',
    '-NonInteractive',
    '-Command',
    '(Get-Item -LiteralPath $env:FAKE_VERSION_EXECUTABLE).VersionInfo.ProductVersion'
  ], {
    encoding: 'utf8',
    env: {
      ...process.env,
      FAKE_VERSION_EXECUTABLE: executable
    }
  });

  assert.equal(result.status, 0, result.stderr + result.stdout);
  return result.stdout.trim();
}

const controlledProductVersion = productVersion(process.execPath);
const controlledVersionMatch = controlledProductVersion.match(
  /^(?<version>\d+\.\d+\.\d+)(?:\.\d+)?(?:\+.*)?$/
);
assert.ok(
  controlledVersionMatch,
  `The controlled executable has an unsupported ProductVersion: '${controlledProductVersion}'`
);
const controlledVersion = controlledVersionMatch.groups.version;

function olderVersion(version) {
  const [major, minor, patch] = version.split('.').map(Number);
  if (patch > 0) {
    return `${major}.${minor}.${patch - 1}`;
  }
  if (minor > 0) {
    return `${major}.${minor - 1}.0`;
  }
  assert.ok(major > 0, `Cannot derive an older release than ${version}`);
  return `${major - 1}.0.0`;
}

function fixture({
  expectedHash,
  installed,
  metadata = {}
} = {}) {
  const directory = mkdtempSync(join(tmpdir(), 'streamstudio-install-test-'));
  const assets = join(directory, 'assets');
  const bin = join(directory, 'bin');
  const localAppData = join(directory, 'local-app-data');
  const runnerTemp = join(directory, 'runner-temp');
  const installerLaunchLog = join(directory, 'installer-launched');
  mkdirSync(assets);
  mkdirSync(bin);
  mkdirSync(join(localAppData, 'StreamStudio', 'current'), { recursive: true });
  mkdirSync(runnerTemp);

  const releaseVersion = installed === 'current'
    ? controlledVersion
    : installed === 'newer'
      ? olderVersion(controlledVersion)
      : '1.2.3';
  const installedExe = join(localAppData, 'StreamStudio', 'current', 'StreamStudio.exe');
  if (installed === 'unparseable') {
    writeFileSync(installedExe, 'not a Windows executable');
  } else if (installed) {
    copyFileSync(process.execPath, installedExe);
  }

  const installer = Buffer.from('a verified installer fixture');
  const hash = createHash('sha256').update(installer).digest('hex');
  writeFileSync(join(assets, 'StreamStudio-win-Setup.exe'), installer);
  writeFileSync(join(assets, 'SHA256SUMS.txt'), `${expectedHash ?? hash}  StreamStudio-win-Setup.exe\n`);

  const release = {
    tagName: `v${releaseVersion}`,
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

if ($command[0] -eq 'api') {
    $response = @{
        sha = $env:FAKE_GH_COMMIT
        object = @{
            sha = $env:FAKE_GH_COMMIT
            type = 'commit'
        }
    }
    $jqIndex = [Array]::IndexOf($command, '--jq')
    if ($jqIndex -ge 0 -and $jqIndex + 1 -lt $command.Count) {
        $query = [string]$command[$jqIndex + 1]
        if ($query -match 'object\.type') {
            Write-Output 'commit'
        }
        if ($query -match 'object\.sha' -or $query -eq '.sha') {
            Write-Output $env:FAKE_GH_COMMIT
        }
        if ($query -notmatch 'object\.(?:type|sha)' -and $query -ne '.sha') {
            $response | ConvertTo-Json -Depth 3 -Compress
        }
        exit 0
    }
    $response | ConvertTo-Json -Depth 3 -Compress
    exit 0
}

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
  const runner = join(directory, 'run-installer-test.ps1');
  writeFileSync(runner, String.raw`
$installScript = $args[0]
$installArguments = @($args | Select-Object -Skip 1)

function global:Join-Path {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string[]]$Path,

        [Parameter(Mandatory, Position = 1)]
        [string]$ChildPath,

        [switch]$Resolve
    )

    $realLocalAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    if (
        $ChildPath -ceq 'StreamStudio\current\StreamStudio.exe' -and
        $Path.Count -eq 1 -and
        [string]::Equals($Path[0], $realLocalAppData, [StringComparison]::OrdinalIgnoreCase)
    ) {
        $Path = @($env:FAKE_LOCAL_APP_DATA)
    }

    if ($Resolve) {
        Microsoft.PowerShell.Management\Join-Path -Path $Path -ChildPath $ChildPath -Resolve
    }
    else {
        Microsoft.PowerShell.Management\Join-Path -Path $Path -ChildPath $ChildPath
    }
}

function global:Start-Process {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, Position = 0)]
        [string]$FilePath,

        [string[]]$ArgumentList,

        [switch]$Wait,

        [switch]$PassThru,

        [switch]$NoNewWindow
    )

    [IO.File]::AppendAllText(
        $env:FAKE_INSTALLER_LAUNCH_LOG,
        "$FilePath|$($ArgumentList -join ' ')$([Environment]::NewLine)"
    )
    [pscustomobject]@{ ExitCode = 0 }
}

& $installScript @installArguments
`);

  const run = ({
    extraEnv = {},
    force = false
  } = {}) => spawnSync('pwsh', [
    '-NoProfile',
    '-NonInteractive',
    '-File',
    runner,
    script,
    '-Repository',
    'example/StreamStudio',
    '-Release',
    'latest',
    ...(force ? ['-Force'] : []),
    '-WhatIf'
  ], {
    cwd: root,
    encoding: 'utf8',
    env: {
      ...process.env,
      PATH: `${bin}${delimiter}${process.env.PATH ?? ''}`,
      RUNNER_TEMP: runnerTemp,
      GITHUB_STEP_SUMMARY: '',
      FAKE_INSTALLER_LAUNCH_LOG: installerLaunchLog,
      FAKE_LOCAL_APP_DATA: localAppData,
      FAKE_GH_ASSETS: assets,
      FAKE_GH_ATTESTATION_FAIL: '0',
      FAKE_GH_COMMIT: fixtureCommit,
      FAKE_GH_LOG: join(directory, 'gh.log'),
      FAKE_GH_METADATA: join(directory, 'release.json'),
      ...extraEnv
    }
  });

  return {
    directory,
    runnerTemp,
    run,
    installerLaunched: () => existsSync(installerLaunchLog),
    commands: () => readFileSync(join(directory, 'gh.log'), 'utf8')
      .trim()
      .split(/\r?\n/)
      .filter(Boolean)
      .map(line => JSON.parse(line))
  };
}

function hasGhCommand(commands, command, subcommand) {
  return commands.some(arguments_ =>
    arguments_[0] === command && arguments_[1] === subcommand
  );
}

function assertDryRunBoundary(setup, result) {
  assert.equal(result.status, 0, result.stderr + result.stdout);
  assert.match(result.stdout, /SHA-256 verified/);
  assert.match(result.stdout, /GitHub build attestation verified/);
  assert.match(result.stdout, /What if:/);
  assert.ok(hasGhCommand(setup.commands(), 'release', 'download'));
  assert.ok(hasGhCommand(setup.commands(), 'attestation', 'verify'));
  assert.equal(setup.installerLaunched(), false);
  assert.deepEqual(readdirSync(setup.runnerTemp), []);
}

function assertReplacementRefused(setup, result, message) {
  assert.notEqual(result.status, 0);
  assert.match(result.stderr + result.stdout, message);
  assert.equal(hasGhCommand(setup.commands(), 'release', 'download'), false);
  assert.equal(hasGhCommand(setup.commands(), 'attestation', 'verify'), false);
  assert.doesNotMatch(result.stdout, /What if:/);
  assert.equal(setup.installerLaunched(), false);
  assert.deepEqual(readdirSync(setup.runnerTemp), []);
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
    assert.ok(attestation.includes('--source-digest'));
    assert.ok(attestation.includes(fixtureCommit));
    assert.ok(attestation.includes('--deny-self-hosted-runners'));
    const resolution = setup.commands().find(command => command[0] === 'api');
    assert.ok(resolution);
    assert.ok(resolution.includes('repos/example/StreamStudio/commits/v1.2.3'));
    assert.equal(setup.installerLaunched(), false);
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
    assert.equal(setup.installerLaunched(), false);
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('a rejected build attestation stops before installation', () => {
  const setup = fixture();
  try {
    const result = setup.run({ extraEnv: { FAKE_GH_ATTESTATION_FAIL: '1' } });
    assert.notEqual(result.status, 0);
    assert.match(result.stderr + result.stdout, /GitHub attestation verification failed/);
    assert.doesNotMatch(result.stdout, /What if:/);
    assert.equal(setup.installerLaunched(), false);
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('an already-current installation exits successfully without reinstalling when not forced', () => {
  const setup = fixture({ installed: 'current' });
  try {
    const result = setup.run();
    assert.equal(result.status, 0, result.stderr + result.stdout);
    assert.match(result.stdout, /is already installed/);
    assert.equal(hasGhCommand(setup.commands(), 'release', 'download'), false);
    assert.equal(hasGhCommand(setup.commands(), 'attestation', 'verify'), false);
    assert.doesNotMatch(result.stdout, /What if:/);
    assert.equal(setup.installerLaunched(), false);
    assert.deepEqual(readdirSync(setup.runnerTemp), []);
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('Force replaces an already-current installation only through the dry-run boundary', () => {
  const setup = fixture({ installed: 'current' });
  try {
    assertDryRunBoundary(setup, setup.run({ force: true }));
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('a newer installed version is refused without Force', () => {
  const setup = fixture({ installed: 'newer' });
  try {
    assertReplacementRefused(setup, setup.run(), /is newer than .*Pass -Force only to approve a rollback/);
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('Force replaces a newer installed version only through the dry-run boundary', () => {
  const setup = fixture({ installed: 'newer' });
  try {
    assertDryRunBoundary(setup, setup.run({ force: true }));
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('an unparseable installed version is refused without Force', () => {
  const setup = fixture({ installed: 'unparseable' });
  try {
    assertReplacementRefused(setup, setup.run(), /cannot be compared with .*Pass -Force/);
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('Force replaces an unparseable installed version only through the dry-run boundary', () => {
  const setup = fixture({ installed: 'unparseable' });
  try {
    assertDryRunBoundary(setup, setup.run({ force: true }));
  } finally {
    rmSync(setup.directory, { recursive: true, force: true });
  }
});

test('the workflow only installs on an approved dedicated runner group from main', () => {
  const workflow = readFileSync(workflowPath, 'utf8').replace(/\r\n/g, '\n');

  assert.match(workflow, /^on:\n  workflow_dispatch:/m);
  assert.doesNotMatch(workflow, /^\s+(push|pull_request|schedule):/m);
  assert.match(
    workflow,
    /if: github\.ref == 'refs\/heads\/main' && github\.event\.repository\.owner\.type == 'Organization'/
  );
  assert.match(workflow, /runs-on:\n      group: streamstudio-deploy\n      labels: \[self-hosted, Windows, X64, streamstudio-deploy\]/);
  assert.match(workflow, /environment: streamstudio-deploy/);
  assert.match(workflow, /permissions:\n      contents: read\n      attestations: read/);
  assert.match(workflow, /persist-credentials: false/);
  assert.match(workflow, /uses: actions\/checkout@[0-9a-f]{40}/);
});

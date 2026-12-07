#!/usr/bin/env bash
# Mirrors .github/workflows/build.yml steps 1:1 minus Unity licensing, so the
# workflow is proven green locally before any push burns an Actions run.
# Usage: bash scripts/ci_local.sh   (expect LOCAL_CI_OK)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export PATH="$HOME/.dotnet:$PATH"

echo "== step: pin/select .NET SDK 8"
if ! dotnet --version 2>/dev/null | grep -q '^8\.0\.'; then
  echo "global.json pins sdk 8.0.424 rollForward latestPatch; installed sdks:"
  dotnet --list-sdks || true
  if ! dotnet --list-sdks | grep -q '^8\.0\.'; then
    echo "no 8.0 sdk installed" >&2; exit 1
  fi
fi
echo "   using sdk: $(dotnet --version)"

echo "== step: dotnet publish Tools/UmaLauncher (CI flags)"
rm -rf /tmp/ci_launcher_out
REF_VERSION="0.0.0-local"
if [[ "${GITHUB_REF:-}" == refs/tags/v* ]]; then REF_VERSION="${GITHUB_REF#refs/tags/v}"; fi
dotnet publish Tools/UmaLauncher/UmaLauncher.csproj -c Release -r win-x64 \
  --self-contained false -p:PublishSingleFile=true -p:EnableWindowsTargeting=true \
  -p:Version="$REF_VERSION" -o /tmp/ci_launcher_out >/tmp/ci_dotnet.log 2>&1 || { tail -20 /tmp/ci_dotnet.log; exit 1; }
test -f /tmp/ci_launcher_out/UmaLauncher.exe || { echo "no exe emitted" >&2; exit 1; }
# PublishSingleFile only bundles managed dlls; the sqlite native provider must
# ride alongside as a loose file or the launcher throws the SQLiteConnection
# type-initializer dialog on machines without it.
test -f /tmp/ci_launcher_out/e_sqlite3.dll || { echo "e_sqlite3.dll missing from publish output (broken SQLite init)" >&2; exit 1; }
cp -r Tools/UmaLauncher/lang /tmp/ci_launcher_out/lang
cp -r Tools/UmaLauncher/assets /tmp/ci_launcher_out/assets
python3 - <<'PY'
d = open('/tmp/ci_launcher_out/UmaLauncher.exe','rb').read()
needles = ['selection.json','Config.json','main_path','DanceLab.exe']
missing = [n for n in needles if n.encode('utf-16-le') not in d]
print('   exe bytes:', len(d), 'needles missing:', missing or 'none')
assert not missing, missing
PY

echo "== step: yaml well-formed + structural assertions"
python3 - <<'PY'
import re
wf = open('.github/workflows/build.yml').read()
try:
    import yaml
    doc = yaml.safe_load(wf)
    steps = [s.get('name') for s in doc['jobs']['build']['steps']]
except ImportError:
    steps = re.findall(r'- name: (.+)', wf)
need = ['Pin .NET SDK 8 for the launcher', 'Build Windows player', 'Build UmaLauncher',
        'Package Windows build', 'Write release digest', 'Upload workflow artifact',
        'Publish GitHub Release']
for n in need:
    assert n in steps, f'missing step: {n}'
body = '\n'.join(doc['jobs']['build']['steps'][i]['run'] for i in range(len(doc['jobs']['build']['steps'])) if isinstance(doc['jobs']['build']['steps'][i], dict) and 'run' in doc['jobs']['build']['steps'][i]) if 'yaml' in dir() else wf
assert '--clobber' in body, 'release step not idempotent'
assert 'set -e' in wf[wf.find('Publish GitHub Release'):], 'release step must run under set -e so gh failures abort the step'
assert 'Write-Host' not in wf[wf.find('Publish GitHub Release'):], 'powershell Write-Host leaks into shell: bash step'
assert 'gh release view "$RELEASE_TAG" --json assets' in wf, 'release step must verify the release exists with assets after publishing'
assert '$null' not in wf[wf.find('Publish GitHub Release'):], 'release step uses powershell $null under shell: bash (ambiguous redirect on git-bash)'
assert 'catalog.json' not in body, 'catalog.json leaked into CI'
# every push publishes the rolling release named by its branch or tag.
release_step = wf[wf.find('- name: Publish GitHub Release'):]
assert 'if:' not in release_step.split('run:', 1)[0], 'branch pushes must publish their downloadable release automatically'
assert "github.ref_name }}" in release_step, 'the release tag must follow the pushed ref'
assert "inputs.release_tag" in release_step, 'a manual release tag must override the branch name'
assert '--target "$BUILD_SHA"' in release_step, 'a manual version release must point at the built commit'
trigger_block = wf[:wf.find('permissions:')]
assert 'refs/tags/experimental' not in trigger_block, 'the experimental tag must not be a workflow trigger (it would double-build)'
assert 'git/refs/tags/$RELEASE_TAG' in wf, 'the rolling tag must be moved to the built commit'
print('   steps:', steps)
PY

echo "== step: il2cpp shipping guarantees (settings + build entrypoint)"
python3 - <<'PY'
import re
psa = open('ProjectSettings/ProjectSettings.asset').read()
sb = re.search(r'scriptingBackend:\n\s*Standalone:\s*(\d+)', psa)
assert sb and sb.group(1) == '1', 'standalone scriptingBackend must be 1 (il2cpp)'
bc = open('Assets/Editor/dance_lab_build.cs').read()
assert 'ScriptingImplementation.IL2CPP' in bc and 'refusing to ship a mono build' in bc, \
    'build entrypoint must refuse non-il2cpp builds'
assert 'DANCE_ALLOW_MONO_BUILD' in bc, 'local mono escape hatch missing'
wf = open('.github/workflows/build.yml').read()
assert 'Test-Path "$stage/GameAssembly.dll"' in wf, 'CI must assert GameAssembly.dll in the staged player'
assert 'launcher_out/e_sqlite3.dll' in wf, 'CI must copy e_sqlite3.dll into the release'
print('   standalone backend = il2cpp, GameAssembly assert + e_sqlite3 copy present in CI')
PY

echo "== step: script compile smoke (Unity editor, no il2cpp codegen) + optional full build"
if [ -n "${UNITY_EDITOR:-}" ]; then
  "$UNITY_EDITOR" -batchmode -nographics -quit -silent-crashes \
    -projectPath "$ROOT" -executeMethod dance_lab_build.SmokeCompile \
    -logFile /tmp/ci_smoke_build.log >/dev/null 2>&1 || { tail -30 /tmp/ci_smoke_build.log; exit 1; }
  grep -q 'SMOKE_DONE' /tmp/ci_smoke_build.log || { echo "SMOKE_DONE missing" >&2; tail -30 /tmp/ci_smoke_build.log; exit 1; }
  ERR=$(grep -c 'error CS' /tmp/ci_smoke_build.log || true)
  echo "   SMOKE_DONE, error CS lines: $ERR"
  [ "$ERR" = "0" ] || { grep -m10 'error CS' /tmp/ci_smoke_build.log; exit 1; }
  if [ "${DANCE_FULL_PLAYER_BUILD:-0}" = "1" ]; then
    echo "   DANCE_FULL_PLAYER_BUILD=1: running full player build (mono allowed locally)"
    DANCE_ALLOW_MONO_BUILD=1 "$UNITY_EDITOR" -batchmode -nographics -quit -silent-crashes \
      -projectPath "$ROOT" -executeMethod dance_lab_build.Run \
      -logFile /tmp/ci_player_build.log >/dev/null 2>&1 || { tail -30 /tmp/ci_player_build.log; exit 1; }
    grep -q 'BUILD_OK' /tmp/ci_player_build.log || { echo "BUILD_OK missing" >&2; grep -m5 'error CS' /tmp/ci_player_build.log; exit 1; }
  fi
else
  echo "   UNITY_EDITOR not set; skipping Unity half (CI-only concern there)"
fi

echo "== step: package layout mirrors the CI stage (player + launcher siblings)"
# locally the win_build may be a mono capture build (no il2cpp module on this
# box) — that is allowed only with the explicit hatch; a GameAssembly.dll build
# must always package strictly.
if test -f win_build/DanceLab-Windows-x64/GameAssembly.dll; then
  bash scripts/package_release.sh >/tmp/ci_pack.log 2>&1 || { tail -20 /tmp/ci_pack.log; exit 1; }
else
  echo "   local win_build is mono (capture rig); packaging with the mono hatch"
  DANCE_ALLOW_MONO_PACKAGE=1 bash scripts/package_release.sh >/tmp/ci_pack.log 2>&1 || { tail -20 /tmp/ci_pack.log; exit 1; }
fi
for f in dist/DanceLab.exe dist/UmaLauncher.exe dist/e_sqlite3.dll dist/assets dist/lang dist/DanceLab_Data; do
  test -e "$f" || { echo "dist missing $f" >&2; exit 1; }
done
# release hygiene: a packaged player must be il2cpp unless this run is the
# explicit local mono-capture packaging (then MonoBleedingEdge must stay).
if ! test -f dist/GameAssembly.dll; then
  test -d dist/MonoBleedingEdge || { echo "mono pack without MonoBleedingEdge is unrunnable" >&2; exit 1; }
fi
! test -e dist/catalog.json || { echo "dist still has catalog.json" >&2; exit 1; }
rm -rf dist
echo "LOCAL_CI_OK"

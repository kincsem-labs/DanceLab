# DanceLab

## Summary

DanceLab is a Windows practice room for learning Uma Musume concert dances. It reads the cast, choreography, and music from your game install and shows the dance in a mirrored view. Authored jumps stay in the air while ordinary footwork remains planted. No game assets are included.

Download the Windows zip from [Releases](https://github.com/totallynotbrent/DanceLab/releases), extract it, and run `UmaLauncher.exe` next to `DanceLab.exe`. The player opens in dynamic camera mode; use the static-camera checkbox for a fixed view, scroll to tilt from front to top view, and Shift+scroll to zoom.

## Project structure

```text
DanceLab/
├── Assets/
│   ├── DanceLab/       # game loading, playback, camera, and audio
│   └── Editor/         # Unity build entry points
├── Packages/           # Unity package manifest
├── ProjectSettings/    # Unity project settings
├── Tools/UmaLauncher/  # Windows launcher and updater
├── scripts/            # local build, packaging, and verification tools
└── .github/workflows/  # Windows CI build
```

## Architecture

```mermaid
graph TD
    Launcher[UmaLauncher] -->|Config.json and selection.json| Player[DanceLab player]
    Install[Local game install] --> Loader[Game asset loader]
    Loader --> Player
    Player --> Playback[Synchronized dance and music]
    Playback --> View[Mirrored practice view]
```

## Testing

Set `UNITY_EDITOR` to your Unity executable and run the local gate:

```sh
UNITY_EDITOR=/path/to/Unity bash scripts/ci_local.sh
```

A passing run ends with `LOCAL_CI_OK`.

## Contributing

Keep game assets, local captures, and credentials out of the repository. Run the local gate before opening a pull request.

## License summary

MIT for the original project source. Third-party components retain their own terms, including the HCA decoder license in `Assets/DanceLab/Plugins/ClHcaSharp/COPYING`. The license does not cover Uma Musume game assets, which are read from your own game install.

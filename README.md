# DanceLab

Practice room for learning Uma Musume concert dances from your own copy of the game. It replays the game's motion clips in a mirrored view, so you can follow along like a dance tutorial video.

Everything loads from your local game install at runtime; no game assets are bundled. Any concert with live motion in the install can be loaded, with its cast, formation, clips and karaoke track read from the game files.

Each performer's clip schedule comes from the concert's own worksheet in the install, so a performer who changes dance part mid-song does so at the frame the game authored. The dance room follows the window size, and a performer keeps the stage movement the clip gives her unless it carries her out of the room.

Each performer's place on the stage comes from the same worksheet, so the concert's own staging is kept: the spots move with the song as the game authored them, and the clip's travel rides on top of the spot. The stage track is not treated as a snap, so a deliberate stage move is never clamped away. A concert with more performers than DanceLab shows keeps the game's place order for the slots it does show.

A concert the game stores no cast for is still playable. The original game lets the player choose the performers there, so DanceLab fills the five slots from the characters the install dresses for a live concert, and the launcher offers every character for such a song. A performer is taken only when the install actually carries a body for them, so a character the game lists only as a background extra does not take a slot. The whole install's body list is read, so a character with a high id is found as readily as a low one.

Download the latest zip from the GitHub releases, unzip it, and run `UmaLauncher.exe` next to `DanceLab.exe`.

## License summary

No license chosen yet.

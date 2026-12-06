# DanceLab

Practice room for learning Uma Musume concert dances from your own copy of the game. It replays the game's motion clips in a mirrored view, so you can follow along like a dance tutorial video.

Everything loads from your local game install at runtime; no game assets are bundled. Any concert with live motion in the install can be loaded, with its cast, formation, clips and karaoke track read from the game files.

Each performer's clip schedule comes from the concert's own worksheet in the install, so a performer who changes dance part mid-song does so at the frame the game authored. The dance room follows the window size, and a performer keeps the stage movement the clip gives her unless it carries her out of the room.

The dancers can be placed three ways. In `authored` mode the concert's own formation track owns where each performer stands and the clip's own root travel rides on top, so the cast starts in the concert's opening arrangement and then performs its formation inside the room. The room is anchored on that opening arrangement, so the cast starts centred in the room. In `lane` mode the dancers hold a fixed line across the room, one mark per performer, in the concert's own left to right order, and nobody follows the authored stage track. A concert with more performers than DanceLab shows keeps the game's place order for the slots it does show.

The music and the dance share one clock. The dance is held until the concert's audio bank has finished decoding, and from then on the audio is nudged back onto the dance's own song time whenever the two drift apart, so the performers stay on the beat.

The `dynamic` camera frames the live cast rather than the room. Its heading and roll stay locked, and its distance is solved each frame from where the cast actually stands so one performer fills about a third of the frame height. It dollies in and out and trucks sideways with the cast; it never swings around. The angle is solved once the cast has assembled, because a concert opens with one performer and the rest walk on, and it is held for the rest of the concert so the horizon does not move. A cast staged deep into the room gets a shallower angle, which keeps the shot from pulling back until the performers are too small to read. No performer ever fills more than 45 percent of the frame height, so the one nearest the lens cannot hide the rest of the cast.

A concert the game stores no cast for is still playable. The original game lets the player choose the performers there, so DanceLab fills the five slots from the characters the install dresses for a live concert, and the launcher offers every character for such a song. A performer is taken only when the install actually carries a body for them, so a character the game lists only as a background extra does not take a slot. The whole install's body list is read, so a character with a high id is found as readily as a low one.

Download the latest zip from the GitHub releases, unzip it, and run `UmaLauncher.exe` next to `DanceLab.exe`.

The camera's framing is adjustable without a rebuild, through the `DANCE_CAM_FOV`, `DANCE_CAM_BODY_FRACTION`, `DANCE_CAM_MIN_BODY_FRACTION`, `DANCE_CAM_MAX_BODY_FRACTION`, `DANCE_CAM_SPAN_FILL`, `DANCE_CAM_HEIGHT_FRACTION`, `DANCE_CAM_CLEARANCE`, `DANCE_CAM_MIN_PITCH`, `DANCE_CAM_MAX_PITCH`, `DANCE_CAM_AIM_HEIGHT` and `DANCE_CAM_PITCH_LOCK_SPREAD` environment variables. `DANCE_CAM_SPAN_FILL` is the share of the frame's half width the corner dancers' centres reach; 0.9 leaves ten percent of the half width as margin past each of them. The shot frames each dancer's own centre rather than the edge of her reach, so a turn or a raised arm does not move the camera. Each one falls back to the value the shipped shot was built with.

## License summary

No license chosen yet.

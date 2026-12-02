# Handoff from the previous Claude session (2026-11-25)

The previous session ran on the claude.ai Chat side (cloud). It edited files through a mount and could not reach Unity. You're in a local Code session with the Unity MCP connected: use it for compile checks, console reads, scene edits and Play mode instead of screenshots. Joe wants token use kept low.

## Project
- HD2 / Thruster Blitz: a VR 5v5 arena shooter for Quest. Unity 6000.3.10f1, URP, Photon Fusion.
- Repo: C:\Users\joepi\Repos\HD2. Company/logo: Polygon Alley.

## Workflow rules
- Commit straight to main, as Joe (use his git name and email).
- Push only when Joe says "push". You can push directly from here; the old bundle workaround isn't needed.
- Don't commit secrets.
- Don't commit Joe's uncommitted working files unless he asks:
  - the grip/pickup prefabs and ButtonBase.prefab
  - ProjectSettings
  - the Logo folder and Shootout Copy
  - BuildVersion.txt and the walnut materials
  - Shootout.unity (his Low 45 moves) and RoglandClearNight.mat (skybox exposure)
  - the .utmp build junk
- End each commit message with the Co-Authored-By line.

## State
main is 9 commits ahead of origin and not pushed yet:
- 0dae94f Scoreboards: numbers hidden behind walls (TMP-style world-text material), boards 0.3 m wider, 3-digit scores fit (Hd2ScoreBoard.cs)
- a82ead6 / e909b89 Victory dance for the winning team's bots (Hd2EnemyBot.cs: TickDance/StartDance/PoseDance/DanceArm). Arms stay on their own sides (PoseArm inwardBias = 0 for the dance).
- 4ab9da0 Bots fall and land when the match ends instead of freezing in mid-air (SettleToGround)
- ca1fda6 Bots never target or fire through teammates in any mode (Friendly/FriendlyBody via Hd2SpawnField.TeamOf; TeammateInLine SphereCast)
- 5b59ed6 Bot play style depends on the weapon (enum GunStyle):
  - shotgun: rushes in, range 15
  - rockets: seeks high ground, aims at feet
  - shocks: charged shots at feet (Hd2Shocks Bot* API), normal shots aimed direct
- 04fdc07 Company logo at startup on the Title scene (Hd2CompanyLogo.cs, Hd2Splash.shader, Resources/Splash): follows the player's gaze with about a 2 s lag; fades in, holds, fades out
- 38b6de0 / d4b7752 Start menu (Hd2MainMenu.cs replaced Hd2TitleScreen in Title.unity; Hd2ShipRoom.cs builds the spaceship cabin):
  - Tabs: Multiplayer, Profile, Options, Controls, Customize ("coming soon"), Quit, with the build version under the last tab
  - Text is TextMeshPro (it was pixelated before)
  - Room height 3.4 m (made 30% taller); the monitor is now vertical
  - Hd2Settings.cs holds the volumes, smooth turn and snap angle; Hd2Audio.cs and Resources/Audio/Hd2Mixer.mixer handle mixer routing

## Not verified in the headset yet
- The cabin/menu look and readability, the dance, and the bot weapon styles.

## Open questions waiting on Joe
1. Charged pistol shots sometimes "stick to walls" instead of bouncing. No cause found from reading the code. Asked: does the ball stay stuck, or is it just a mark left behind? On which surfaces? From what range?
2. Should the skybox exposure change and the Shootout Low 45 moves be committed?

(Delete this file once you've read it. It isn't meant to be committed.)

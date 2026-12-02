Axis Football 2027 - Mods folder guide (AxisModCore 0.64.0). Lines here are documentation only; the game ignores _README files.

Every folder in Mods\ and what it is for. Each folder has its own _README.txt with the full format.

  Team Mods\        Custom teams (one folder per team). See "Example Testers" for a complete, working team.
  Team Exports\     Where Team Suite > EXPORT TEAM writes a team as a mod-team folder (move it to Team Mods\ to use it).
  Playbooks\        Offense\ and Defense\ playbooks made in the Playbook Editor (EXPORT writes them here).
  Plays\            Offense\ and Defense\ plays made in the Play Creator (one small .txt per play).
  DraftClasses\     .csv draft classes offered when a franchise starts its next season (mod: Custom Draft Class).
  Music\            Your own .mp3 / .ogg / .wav menu music (mod: Options > Audio > MENU PLAYLIST = MY MUSIC).
  Fonts\            Extra jersey number / name-bar letter fonts from .ttf / .otf files (mod: Custom Fonts).
  Banners\          Stadium banner (ad board) images (mod: Banners). _list.txt lists the placements seen.
  Player Portraits\ Player portraits by skin tone and body size (Skin Tone 1-5\Large or Small\<id>.png).
  Coach Portraits\  Coach portraits by skin type (Skin Type 1-...\<id>.png).
  Logs\             Written by the game and the mod (team-mod load logs, sim game logs). Nothing to put here.

General rules
  - Text files are plain "Key=Value" lines; lines starting with # are comments. Keys are case-sensitive as shown.
  - Colors (TEAM.TXT, uniforms) accept RGB:r,g,b[,a] (0-255), HSV:hue,s,v[,a] (hue 0-360, s/v 0.0-1.0), HUE:deg,
    or the old r,g,b form. Decimals always use a dot.
  - PNG art must be the exact sizes listed in each folder's README (the game does not resize most of it).
  - Restart the game after adding or changing mod files.

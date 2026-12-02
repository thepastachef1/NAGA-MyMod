PART STYLES - add any of these lines to a uniform's .txt (Mods/Team Mods/<team>/Uniforms/<uniform>.txt)

  GLOVE_COLOR=RGB: 0, 0, 0       recolour gloves, keeping the shading   (RGB: r, g, b | RGB: gray | #RRGGBB | name | COLOR1..COLOR4)
  GLOVE_STYLE=<name>             paste Mods/PartStyles/Gloves/<name>.png (1024x1024 sheet) over the gloves
  CLEAT_COLOR=BLACK              recolour cleats
  CLEAT_STYLE=<name>             paste Mods/PartStyles/Cleats/<name>.png
  SOCK_STYLE=BAND                SOLID | BAND | STRIPES | <name> (pastes Mods/PartStyles/Socks/<name>.png)
  SOCK_COLOR1=RGB: 255          main sock colour
  SOCK_COLOR2=RED               second colour (band / stripe)
  SOCK_FLIP=Y                   turn the generated pattern upside down
  SLEEVE_MODE=SLEEVES           NONE | BAND | SLEEVES | DEFAULT

Names: WHITE BLACK GRAY SILVER RED NAVY BLUE LIGHTBLUE GREEN GOLD YELLOW ORANGE PURPLE MAROON TEAL PINK
COLOR1..COLOR4 mean that uniform's JERSEY_COLOR1..4.

The game's own texture files are never changed. Take a line out and the original look comes back (restart the game).
Re-saving a uniform in the game's editor rewrites the file and drops these lines.

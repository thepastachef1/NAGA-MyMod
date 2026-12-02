import sys, os
from PIL import Image
hexv = sys.argv[1].lstrip("#")
rgb = tuple(int(hexv[i:i+2], 16) for i in (0, 2, 4))
d = "StadiumTextures/Buffalo"
o = d + "/_originals/Canopy_01_Base_Color.png"
size = Image.open(o).size if os.path.exists(o) else (1024, 1024)
Image.new("RGBA", size, rgb + (255,)).save(d + "/Canopy_01_Base_Color.png")
print("canopy texture set to", hexv.upper(), size)

import sys, os, shutil, time
from PIL import Image, ImageOps
bak = "Banners_flipbackup_" + time.strftime("%Y%m%d%H%M")
os.makedirs(bak, exist_ok=True)
for name in sys.argv[1:]:
    path = os.path.join("Banners", name)
    if not os.path.isfile(path): print("not found:", name); continue
    shutil.copy(path, os.path.join(bak, name))
    ImageOps.flip(Image.open(path)).save(path)
    print("flipped", name)

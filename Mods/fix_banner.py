import sys, os, shutil, time
from PIL import Image, ImageOps
ops = {"vflip": ImageOps.flip, "hflip": ImageOps.mirror, "rot": lambda im: im.rotate(180)}
op = sys.argv[1]
bak = "Banners_fixbackup_" + time.strftime("%Y%m%d%H%M%S"); os.makedirs(bak)
for name in sys.argv[2:]:
    path = os.path.join("Banners", name)
    if not os.path.isfile(path): print("not found:", name); continue
    shutil.copy(path, os.path.join(bak, name))
    ops[op](Image.open(path)).save(path)
    print(op, name)

import os as _os, sys as _sys, glob as _glob
for _d in _glob.glob(_os.path.join(_sys.prefix, "Lib", "site-packages", "nvidia", "*", "bin")):
    _os.add_dll_directory(_d); _os.environ["PATH"] = _d + _os.pathsep + _os.environ["PATH"]
import cv2, numpy as np, onnxruntime as ort
ort.preload_dlls()
from rtmlib import Wholebody
m = Wholebody(mode="performance", backend="onnxruntime", device="cuda")
c = cv2.VideoCapture(_sys.argv[1]); tiles = []
HAND = [(0,1),(1,2),(2,3),(3,4),(0,5),(5,6),(6,7),(7,8),(5,9),(9,10),(10,11),(11,12),(9,13),(13,14),(14,15),(15,16),(13,17),(17,18),(18,19),(19,20),(0,17)]
for i in [40,80,160,200,250,280,470,560,600]:
    c.set(1, i); ok, f = c.read(); f = cv2.flip(f, 1)
    k, s = m(f); k, s = k[0], s[0]
    for base, col in ((91, (255,150,0)), (112, (150,0,255))):
        for a, b in HAND:
            cv2.line(f, tuple(map(int, k[base+a])), tuple(map(int, k[base+b])), col, 2)
    h, w = f.shape[:2]; f = f[0:int(h*0.75), int(w*0.22):int(w*0.78)]
    f = cv2.resize(f, (420, int(420*f.shape[0]/f.shape[1]))); cv2.putText(f, str(i), (6,24), 0, 0.8, (0,255,255), 2); tiles.append(f)
cv2.imwrite(_sys.argv[2], np.vstack([np.hstack(tiles[k:k+3]) for k in range(0,9,3)]))

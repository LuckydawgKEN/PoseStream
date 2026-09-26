"""
PoseStream AI - Step 2: TRAIN the gesture classifier
====================================================
Loads the data you collected, trains a small NEURAL NETWORK (an sklearn
MLPClassifier = multi-layer perceptron), reports how accurate it is, and saves
the trained model to models/gesture_mlp.joblib.

This is the "learning" stage: the network adjusts its weights until it can map
a 99-number pose vector -> the right gesture label.

Run:  .venv\\Scripts\\python.exe src\\gesture\\train.py
"""
import os
import sys
import csv
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from pose_core import CLASSES

from sklearn.neural_network import MLPClassifier
from sklearn.model_selection import train_test_split
from sklearn.metrics import classification_report, confusion_matrix
import joblib

# ---------------------------------------------------------------------------
# Data augmentation helpers -- expand the training set for FREE:
#   MIRROR : flip left<->right. A 'left_up' sample becomes a valid 'right_up'
#            one, doubling data and teaching perfect left/right symmetry.
#   JITTER : add tiny random noise so the model tolerates real tracking wobble
#            instead of memorising exact numbers.
# ---------------------------------------------------------------------------
# MediaPipe 33-landmark left<->right symmetric index pairs
_MIRROR_PAIRS = [(1,4),(2,5),(3,6),(7,8),(9,10),(11,12),(13,14),(15,16),
                 (17,18),(19,20),(21,22),(23,24),(25,26),(27,28),(29,30),(31,32)]
_PERM = list(range(33))
for _a, _b in _MIRROR_PAIRS:
    _PERM[_a], _PERM[_b] = _b, _a

def mirror_features(f):
    p = f.reshape(33, 3).copy()
    p[:, 0] *= -1.0             # flip the left-right (x) axis
    return p[_PERM].flatten()   # then swap left<->right joints

def mirror_label(idx):
    name = CLASSES[idx]
    if name.startswith("left"):    swp = "right" + name[4:]
    elif name.startswith("right"): swp = "left" + name[5:]
    else:                          swp = name
    return CLASSES.index(swp) if swp in CLASSES else idx

HERE = os.path.dirname(os.path.abspath(__file__))
DATA = os.path.join(HERE, "..", "..", "data", "gestures.csv")
OUT  = os.path.join(HERE, "..", "..", "models", "gesture_mlp.joblib")

# ---- load ----
if not os.path.exists(DATA):
    raise SystemExit(f"No dataset at {DATA}. Run collect.py first.")
X, y = [], []
with open(DATA, newline="") as f:
    r = csv.reader(f); next(r, None)
    for line in r:
        y.append(int(line[0]))
        X.append([float(v) for v in line[1:]])
X = np.array(X, dtype=float)
y = np.array(y, dtype=int)
print(f"Loaded {len(y)} samples, {X.shape[1]} features each.")

present = sorted(set(y.tolist()))
for i in present:
    print(f"  {CLASSES[i]:10s}: {(y == i).sum()}")
if len(present) < 2:
    raise SystemExit("Need at least 2 different classes with data. Collect more.")
if len(y) < 40:
    print("WARNING: very few samples - accuracy will be unreliable. Aim for 200+/class.")

# ---- BALANCE the classes so the model isn't biased toward whichever pose you
# recorded most. We randomly downsample each class to the size of the smallest.
rng = np.random.default_rng(0)
by_class = {i: np.where(y == i)[0] for i in present}
minc = min(len(idx) for idx in by_class.values())
keep = np.concatenate([rng.choice(idx, size=minc, replace=False) for idx in by_class.values()])
X, y = X[keep], y[keep]
print(f"\nBalanced to {minc}/class -> {len(y)} samples total for training.")

# ---- split so we can HONESTLY measure accuracy on unseen frames ----
Xtr, Xte, ytr, yte = train_test_split(X, y, test_size=0.25, random_state=0, stratify=y)

# ---- AUGMENT the TRAINING set only (augmenting the test set would make the
# accuracy score dishonest). Mirror doubles it; jitter adds noisy copies. ----
AUG_JITTER   = 2          # number of jittered copies to add
JITTER_SIGMA = 0.02       # noise size (features are torso-normalised ~O(1))
rng2 = np.random.default_rng(1)

mX = np.array([mirror_features(x) for x in Xtr])
mY = np.array([mirror_label(int(t)) for t in ytr])
Xbase = np.vstack([Xtr, mX])              # originals + mirrored
ybase = np.concatenate([ytr, mY])
partsX, partsY = [Xbase], [ybase]
for _ in range(AUG_JITTER):
    partsX.append(Xbase + rng2.normal(0, JITTER_SIGMA, Xbase.shape))
    partsY.append(ybase)
Xtr = np.vstack(partsX)
ytr = np.concatenate(partsY)
print(f"Augmented training set: {len(ybase)//2} -> {len(ytr)} samples "
      f"(mirror x2, +{AUG_JITTER} jittered copies).")

# ---- the neural network ----
clf = MLPClassifier(hidden_layer_sizes=(64, 32), activation="relu",
                    max_iter=1000, early_stopping=True, random_state=0)
clf.fit(Xtr, ytr)

acc = clf.score(Xte, yte)
print(f"\nTest accuracy on unseen frames: {acc*100:.1f}%")
names = [CLASSES[i] for i in present]
print("\nPer-class report:")
print(classification_report(yte, clf.predict(Xte), labels=present, target_names=names, zero_division=0))
print("Confusion matrix (rows=true, cols=pred):")
print(confusion_matrix(yte, clf.predict(Xte), labels=present))

# ---- save model + the class list it was trained with ----
joblib.dump({"model": clf, "classes": CLASSES}, OUT)
print(f"\nSaved model -> {OUT}")
print("Next: run it live with  src/gesture/infer.py")

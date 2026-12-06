# -*- mode: python ; coding: utf-8 -*-
import os
import mediapipe
from PyInstaller.utils.hooks import collect_all

# mediapipe's own modules/ folder, located from whichever venv runs the build
datas = [('models', 'models'), (os.path.join(os.path.dirname(mediapipe.__file__), 'modules'), 'mediapipe/modules')]
binaries = []
hiddenimports = ['camera', 'one_euro', 'subject_lock', 'preview_server', 'hand_tracker', 'depth_fix',
                 # v0.24 GPU mode (imported lazily, so PyInstaller cannot see them)
                 'hmr_backend', 'instanthmr', 'instanthmr.inference', 'instanthmr.models',
                 'instanthmr.skeleton', 'instanthmr.smoothing']
tmp_ret = collect_all('mediapipe')
datas += tmp_ret[0]; binaries += tmp_ret[1]; hiddenimports += tmp_ret[2]
# onnxruntime (DirectML build in the GPU-mode venv); absent in a CPU-only venv
try:
    tmp_ret = collect_all('onnxruntime')
    datas += tmp_ret[0]; binaries += tmp_ret[1]; hiddenimports += tmp_ret[2]
except Exception:
    pass
tmp_ret = collect_all('pygrabber')
datas += tmp_ret[0]; binaries += tmp_ret[1]; hiddenimports += tmp_ret[2]
tmp_ret = collect_all('comtypes')
datas += tmp_ret[0]; binaries += tmp_ret[1]; hiddenimports += tmp_ret[2]


a = Analysis(
    ['src/pose_sender.py'],
    pathex=['src'],
    binaries=binaries,
    datas=datas,
    hiddenimports=hiddenimports,
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=[],
    noarchive=False,
    optimize=0,
)
pyz = PYZ(a.pure)

exe = EXE(
    pyz,
    a.scripts,
    [],
    exclude_binaries=True,
    name='posestream-vision',
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=True,
    console=True,
    disable_windowed_traceback=False,
    argv_emulation=False,
    target_arch=None,
    codesign_identity=None,
    entitlements_file=None,
)
coll = COLLECT(
    exe,
    a.binaries,
    a.datas,
    strip=False,
    upx=True,
    upx_exclude=[],
    name='posestream-vision',
)

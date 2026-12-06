"""InstantHMR inference, vendored from github.com/Naturalpad-studio/InstantHMR (Apache-2.0, see LICENSE).

Only the parts PoseStream needs: the ONNX graphs, the MHR body graph and the pose filter.
The RF-DETR detector (PyTorch) and the Rerun viewer are left out -- PoseStream gives its
own person box from the MediaPipe body. Changes: a "dml" (DirectML) device.
Model WEIGHTS are under the SAM License (medium: non-commercial) and are not part of this code.
"""
from .inference import HMRPrediction, InstantHMR
from .models import DEFAULT_FIT, DEFAULT_MODEL, MODELS, resolve_model
from .skeleton import JOINT_NAMES, SKELETON_EDGES

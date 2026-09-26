"""
One Euro Filter  (Casiez, Roussel & Vogel, 2012)
================================================
The fix for "shaky/jittery" landmarks. A plain average smooths jitter but adds
lag (your avatar lags behind you). The One Euro Filter is *adaptive*:

    * when you hold still  -> it smooths HARD  (kills the vibration)
    * when you move fast   -> it smooths LESS (stays responsive, low lag)

It does this by making the low-pass cutoff frequency depend on how fast the
signal is changing:   f_cutoff = min_cutoff + beta * |speed|

Two knobs you actually tune:
    min_cutoff : lower = smoother but laggier when still   (try 0.5 - 2.0)
    beta       : higher = snappier during fast motion       (try 0.0 - 1.0)

This version is vectorised with NumPy so one filter smooths a whole array of
coordinates (e.g. all 33 landmarks x 3 axes) in one call.
"""

import math
import numpy as np


class OneEuroFilter:
    def __init__(self, min_cutoff=1.0, beta=0.3, d_cutoff=1.0):
        self.min_cutoff = min_cutoff      # baseline smoothing when still
        self.beta = beta                  # how much motion loosens the filter
        self.d_cutoff = d_cutoff          # smoothing for the speed estimate
        self.x_prev = None                # last filtered value  (array)
        self.dx_prev = None               # last filtered speed  (array)
        self.t_prev = None                # last timestamp (seconds)

    @staticmethod
    def _alpha(cutoff, dt):
        # smoothing factor of a standard exponential low-pass, per element
        tau = 1.0 / (2.0 * math.pi * cutoff)
        return 1.0 / (1.0 + tau / dt)

    def reset(self):
        """Call when the tracked thing disappears (e.g. a hand leaves frame),
        so it doesn't 'snap' from a stale position when it comes back."""
        self.x_prev = self.dx_prev = self.t_prev = None

    def __call__(self, x, t):
        """x: array-like of values to smooth. t: timestamp in SECONDS."""
        x = np.asarray(x, dtype=float)
        if self.x_prev is None:                     # first sample -> pass through
            self.x_prev = x
            self.dx_prev = np.zeros_like(x)
            self.t_prev = t
            return x

        dt = t - self.t_prev
        if dt <= 0:                                 # guard against bad timestamps
            dt = 1e-2
        self.t_prev = t

        # 1) estimate + smooth the speed
        dx = (x - self.x_prev) / dt
        a_d = self._alpha(self.d_cutoff, dt)
        dx_hat = a_d * dx + (1.0 - a_d) * self.dx_prev

        # 2) speed-dependent cutoff, then smooth the value
        cutoff = self.min_cutoff + self.beta * np.abs(dx_hat)
        a = self._alpha(cutoff, dt)
        x_hat = a * x + (1.0 - a) * self.x_prev

        self.x_prev = x_hat
        self.dx_prev = dx_hat
        return x_hat

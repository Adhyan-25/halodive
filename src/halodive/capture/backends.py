from PIL import Image
from ..types import DisplayGeometry
from .gate import downscale
from .windows_mask import WindowMaskError, capture_with_exclusions, normalize_executable_names

class CaptureError(RuntimeError):
    pass


class MSSBackend:
    name = "mss"

    def __init__(self, exclude_apps: list[str] | None = None) -> None:
        try:
            self.exclude_apps = normalize_executable_names(exclude_apps)
        except WindowMaskError as exc:
            raise CaptureError(str(exc)) from exc
        import mss
        # mss objects are thread-affine on Windows (capture runs on the
        # Capturer thread), so create one per grab instead of sharing it.
        self._mss = mss.MSS

    def grab(self, display: DisplayGeometry, max_edge: int) -> Image.Image:
        region = {
            "left": int(display.x),
            "top": int(display.y),
            "width": int(display.width_pt),
            "height": int(display.height_pt),
        }
        def grab_image() -> Image.Image:
            with self._mss() as sct:
                shot = sct.grab(region)
            # ScreenShot.bgra copies the whole buffer. Pillow can read raw directly
            # and still give us an independent RGB image.
            pixels = getattr(shot, "raw", None)
            if pixels is None:
                pixels = shot.bgra
            return Image.frombytes("RGB", shot.size, pixels, "raw", "BGRX")

        if self.exclude_apps:
            try:
                img = capture_with_exclusions(display, self.exclude_apps, grab_image)
            except WindowMaskError as exc:
                raise CaptureError(str(exc)) from exc
        else:
            img = grab_image()
        return downscale(img, max_edge)


def make_backend(prefer: str = "auto", exclude_bundle_ids: list[str] | None = None):
    if prefer == "sck":
        raise CaptureError("ScreenCaptureKit is macOS-only. Choose mss on Windows.")
    if prefer not in ("auto","mss"):
        raise CaptureError(f"Unknown Windows capture backend {prefer}")
    return MSSBackend(exclude_bundle_ids)

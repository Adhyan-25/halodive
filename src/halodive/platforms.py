"""Window sessions only accept Windows key and safety semantics."""
PLATFORMS = ("windows",)


def local_platform() -> str:
    return "windows"


def resolve_platform(platform: str | None) -> str:
    if platform is None:
        return local_platform()
    if platform not in PLATFORMS:
        raise ValueError(f"unknown platform {platform!r}")
    return platform

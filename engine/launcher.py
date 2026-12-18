"""Resolve only known application identities. User text is never a command line."""

import os
import re
import subprocess
import winreg
from pathlib import Path
from urllib.parse import quote_plus

from addresses import reject_address, web_address

APPS = {
    "chrome": ("chrome.exe", r"Google\Chrome\Application"),
    "edge": ("msedge.exe", r"Microsoft\Edge\Application"),
    "brave": ("brave.exe", r"BraveSoftware\Brave-Browser\Application"),
    "firefox": ("firefox.exe", r"Mozilla Firefox"),
    "opera": ("opera.exe", r"Programs\Opera"),
    "notepad": ("notepad.exe", ""),
    "calculator": ("calc.exe", ""),
    "paint": ("mspaint.exe", ""),
    "file explorer": ("explorer.exe", ""),
    "word": ("winword.exe", r"Microsoft Office\root\Office16"),
    "excel": ("excel.exe", r"Microsoft Office\root\Office16"),
    "powerpoint": ("powerpnt.exe", r"Microsoft Office\root\Office16"),
    "vs code": ("code.exe", r"Programs\Microsoft VS Code"),
    "vlc": ("vlc.exe", r"VideoLAN\VLC"),
}
ALIASES = {
    "google chrome": "chrome",
    "chrome browser": "chrome",
    "google chrome browser": "chrome",
    "microsoft edge": "edge",
    "edge browser": "edge",
    "mozilla firefox": "firefox",
    "brave browser": "brave",
    "ms paint": "paint",
    "microsoft paint": "paint",
    "note pad": "notepad",
    "calc": "calculator",
    "explorer": "file explorer",
    "windows explorer": "file explorer",
    "microsoft word": "word",
    "microsoft excel": "excel",
    "microsoft powerpoint": "powerpoint",
    "power point": "powerpoint",
    "visual studio code": "vs code",
    "vscode": "vs code",
    "vlc media player": "vlc",
}


def app_key(name):
    key = " ".join(name.casefold().strip(" .!?,").split())
    return ALIASES.get(key, key)


def candidates(exe, directory):
    if not directory:
        system = Path(os.environ["SystemRoot"])
        yield (system if exe == "explorer.exe" else system / "System32") / exe
    else:
        for var in ("ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA"):
            if os.environ.get(var):
                yield Path(os.environ[var]) / directory / exe
    subkey = r"Software\Microsoft\Windows\CurrentVersion\App Paths" + "\\" + exe
    for hive in (winreg.HKEY_LOCAL_MACHINE, winreg.HKEY_CURRENT_USER):
        for view in (winreg.KEY_WOW64_64KEY, winreg.KEY_WOW64_32KEY):
            try:
                with winreg.OpenKey(hive, subkey, 0, winreg.KEY_READ | view) as entry:
                    value, kind = winreg.QueryValueEx(entry, "")
                    if kind in (winreg.REG_SZ, winreg.REG_EXPAND_SZ):
                        yield Path(os.path.expandvars(value.strip('"')))
            except OSError:
                continue
    if exe == "mspaint.exe":
        yield Path(os.environ["LOCALAPPDATA"]) / "Microsoft/WindowsApps/mspaint.exe"


def resolve_app(name):
    key = app_key(name)
    if key not in APPS:
        raise ValueError(
            "Unknown app. Try Chrome, Edge, Firefox, Notepad, Calculator or File Explorer."
        )
    exe, folder = APPS[key]
    for path in candidates(exe, folder):
        if (
            path.is_absolute()
            and not path.drive.startswith("\\")
            and path.name.casefold() == exe
            and path.is_file()
        ):
            return path
    raise ValueError(f"Windows could not find {name}. Check that it is installed.")


BROWSERS = {"chrome", "edge", "brave", "firefox", "opera"}
SITES = {
    "youtube": "https://www.youtube.com/",
    "google": "https://www.google.com/",
    "github": "https://github.com/",
    "gmail": "https://mail.google.com/",
    "chatgpt": "https://chatgpt.com/",
    "reddit": "https://www.reddit.com/",
}


def destination(text):
    text = text.strip().rstrip(".,!?")
    text = re.sub(r"\s+dot\s+|\s*\.\s*", ".", text, flags=re.I)
    result = SITES.get(text.casefold()) or web_address(text)
    if (
        result
        and result.lower().startswith(("https://", "http://"))
        and not reject_address(result)
    ):
        return result
    return None


def routine_site(url):
    """Only a plain HTTPS origin, or our own encoded search generated below."""
    if not url or reject_address(url):
        return False
    if re.fullmatch(r"https://www\.google\.com/search\?q=(?:[a-z0-9+_.~-]|%[0-9a-f]{2})+", url, re.I|re.ASCII):
        return True
    domain = re.fullmatch(r"https://((?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63})/?",
                          url, re.I|re.ASCII)
    return bool(domain and not domain[1].lower().endswith((".local",".internal",".localhost",".lan",".exe")))


def browser_request(text):
    """Interpret only a direct user request. Model proposals never use this grammar."""
    text = re.sub(r"^(?:please|can you|could you)[,\s]+", "", text.strip(), flags=re.I)
    goto = re.fullmatch(r"(?:go to|navigate to|open|visit)\s+(.+)", text, re.I)
    if goto:
        return destination(goto[1])
    search = re.fullmatch(r"(?:search(?: google| the web)?(?: for)?|google)\s+(.+)", text, re.I)
    if search and not re.match(r"(?:this|the|on this|in this) page\b",search[1],re.I):
        query = search[1].strip().rstrip(".")
        if query and query.isprintable() and len(query) <= 512:
            return "https://www.google.com/search?q=" + quote_plus(query)
    return None


def public_navigation(text, spoken=False):
    if spoken:
        text = re.sub(r"\bgoogle dot com\b", "google.com", text.rstrip(".!?"), flags=re.I)
    # shortcut: two known public Google origins, not arbitrary URLs.
    match = re.fullmatch(
        r"(?:open|go to|visit) (?:https://)?((?:www\.)?google\.com)/?",
        text,
        re.I | re.ASCII,
    )
    return "https://" + match[1].lower() + "/" if match else None


def launch_request(text):
    """Split a user-directed app handoff. No model output reaches this parser."""
    match = re.fullmatch(
        r"(?:(?:please|can you|could you|hey halodive|halodive)[,\s]+)*(open(?: up)?|launch|start|switch to|go to)[,\s]+(.+)",
        text.strip(),
        re.I,
    )
    if not match:
        return None
    verb, body = match.groups()
    # Dictation often omits the conjunction between an app and the next verb.
    implied = re.fullmatch(r"(.+?)[,.:!?]*\s+((?:type|press|scroll|go to|navigate to|visit|search)\s+.+)", body, re.I)
    if implied and app_key(re.sub(r"^(?:the|my)\s+", "", implied[1], flags=re.I)) in APPS:
        body = implied[1] + " and " + implied[2]
    parts = re.split(r"\s*,?\s+(?:and then|and|then)\s+", body, maxsplit=1, flags=re.I)
    name = re.sub(r"^(?:the|my)\s+", "", parts[0], flags=re.I).strip(" .!?,")
    key = app_key(name)
    follow = parts[1] if len(parts) > 1 else ""
    if key not in APPS:
        if not follow and destination(name):
            return destination(name), None, "", False
        return None
    switch = verb.lower() == "switch to"
    if key in BROWSERS and follow and not switch:
        url = browser_request(follow)
        if url:
            return key, url, "", False
    return key, None, follow, switch


def app_launch(name, execute, url=None):
    if name.lower().startswith(("https://", "http://")) and not reject_address(name):
        if execute:
            os.startfile(name)
        return
    path = resolve_app(name)
    if execute:
        if url and (
            app_key(name) not in BROWSERS
            or not url.startswith(("https://", "http://"))
            or reject_address(url)
        ):
            raise ValueError("Expected an HTTP or HTTPS address.")
        process = subprocess.Popen(
            [str(path)] + ([url] if url else []),
            cwd=str(path.parent),
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        try:
            code = process.wait(timeout=0.06)
        except subprocess.TimeoutExpired:
            return process.pid
        if code:
            raise ValueError(f"Windows could not start {name} (exit code {code}).")

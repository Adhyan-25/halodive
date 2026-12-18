"""Halodive offline voice and keyboard commands for Windows."""

from __future__ import annotations

import math
import re
from dataclasses import dataclass

from addresses import reject_address, web_address
from packets import VIRTUAL_KEYS

MAX_TYPE_CHARS = 2000
MAX_LINK_CHARS = 2048


def read_chord(chord):
    aliases = {
        "ctrl": "control",
        "cmd": "control",
        "command": "control",
        "esc": "escape",
        "return": "enter",
        "pgup": "pageup",
        "pgdn": "pagedown",
        "del": "delete",
        "spacebar": "space",
        "minus": "-",
        "equals": "=",
    }
    keys = [aliases.get(s, s) for s in chord.lower().split("+")]
    mods = {"control", "alt", "shift"}
    if len(set(keys)) != len(keys) or not all(k in VIRTUAL_KEYS for k in keys):
        return None
    if keys[-1] in mods or not set(keys[:-1]) <= mods:
        return None
    return tuple(keys)


REPEAT_WINDOW_S = 15.0
NOTCH_PX = 120  # one scroll notch: 3 lines of 40 px in screenshot space
DEFAULT_NOTCHES = 3
MAX_NOTCHES = 30
MAX_OPEN_CHARS = 60
PAGE_FRACTION = 0.85  # a page: this much of the frame height, so a little context stays
MAX_PAGES = 10

# Words that make a phrase a task for the model rather than an instant command.
_TASKY = re.compile(
    r"\b(and|then|in|into|on|onto|to|with|for|from|at|about|after|before|until|so|that|which|if)\b|[,;:!?]",
    re.I,
)
_ARTICLE = re.compile(r"^(a|an|the|my|some|this|that|new)\b", re.I)
_OPEN_NAME = re.compile(r"^[\w .'&+~/-]+$")
_POLITE = re.compile(
    r"^(?:please\s+|hey\s+halodive[,\s]+|halodive[,\s]+|can you\s+|could you\s+)+", re.I
)
# For trailing words (also app, folder and key below), match only the last
# separator and strip the rest. On a miss, \s+ retries at every space in a run.
_PLEASE_SUFFIX = re.compile(r"\splease[.!]*$", re.I)
_SCROLL = re.compile(
    r"^scroll\s+(up|down)(?:\s+(?:by\s+)?(\d{1,3})(?:\s+(?:times|notches|steps|lines))?|\s+(a\s+(?:little\s+)?bit|a\s+little|a\s+lot|more))?$",
    re.I,
)
_NUM = {"a": 1, "one": 1, "1": 1, "two": 2, "three": 3, "four": 4, "five": 5}
_PAGE_SCROLL = re.compile(
    r"^(?:scroll|go|move)\s+(up|down)\s+(?:by\s+)?"
    r"(?:(half)\s+(?:a\s+|of\s+a\s+)?|(a|one|two|three|four|five|\d{1,2})\s+(?:full\s+|whole\s+|entire\s+)?)"
    r"(?:page|screen)s?$",
    re.I,
)
_PAGE_KEY = re.compile(r"^page\s+(up|down)$", re.I)
_ANOTHER_PAGE = re.compile(
    r"^(?:another|one\s+more|next)\s+(?:full\s+)?(?:page|screen)$|^another(?:\s+one)?$",
    re.I,
)
_TAB = re.compile(
    r"^(?:(?:go|switch)\s+to\s+)?(?:the\s+)?(next|previous|prev)\s+tab$", re.I
)
_ZOOM = re.compile(r"^zoom\s+(in|out)$", re.I)
_CLICK = re.compile(
    r"^(?:(double|right)[\s-]+)?click(?:\s+(?:here|there|it|that))?$", re.I
)
# Common app shortcuts, English and Spanish, by exact phrasing only: anything
# longer ("find Jev on this page", "go back to the inbox") goes to the model.
# Each is one key chord, so nothing is typed and no text field is involved.
_SHORTCUT_PHRASES = {
    "find": (
        r"find|find\s+(?:on|in)\s+(?:this\s+|the\s+)?page|(?:open|show)\s+(?:the\s+)?find(?:\s+bar)?"
        r"|search\s+(?:on\s+)?(?:this|the)\s+page"
        r"|abr[ea]\s+(?:la\s+)?barra\s+de\s+b[uú]squeda|buscar\s+en\s+(?:la|esta)\s+p[aá]gina"
    ),
    "back": r"(?:go\s+)?back|go\s+back\s+a\s+page|(?:ir\s+)?atr[aá]s|vuelve\s+atr[aá]s|volver(?:\s+atr[aá]s)?|regresar",
    "forward": r"go\s+forward|(?:ir\s+)?adelante|avanzar",  # a bare "forward" could mean an email
    "reload": (
        r"(?:reload|refresh)(?:\s+(?:the|this)\s+page)?"
        r"|(?:recarga|recargar|actualiza|actualizar)(?:\s+(?:la|esta)\s+p[aá]gina)?"
    ),
    "new_tab": r"(?:open\s+)?(?:a\s+)?new\s+tab|(?:abr[ea]\s+)?(?:una\s+)?nueva\s+pesta[nñ]a",
    "undo": r"undo(?:\s+(?:that|it|this))?|deshac(?:er|e)(?:\s+eso)?",
    # Widely shared Windows editing chords. Keep these exact and short so
    # prose such as "copy the link" remains a planner request.
    "select_all": r"select\s+all",
    "copy": r"copy(?:\s+(?:that|it|this))?",
    "cut": r"cut(?:\s+(?:that|it|this))?",
    "paste": r"paste(?:\s+(?:that|it|this))?",
    "redo": r"redo(?:\s+(?:that|it|this))?",
    "save": r"save(?:\s+(?:that|it|this))?",
    "print": r"print(?:\s+(?:that|it|this))?",
    "open_file": r"open\s+(?:a\s+)?file",
    "address": r"(?:focus|select)\s+(?:the\s+)?address\s+bar",
    "browser_address": r"(?:focus|select)\s+(?:the\s+)?url\s+bar",
    "explorer_address": r"(?:focus|select)\s+(?:the\s+)?location\s+bar",
    "downloads": r"(?:show|open)\s+(?:the\s+)?downloads",
    "history": r"(?:show|open)\s+(?:the\s+)?(?:browser\s+)?history",
    "reopen_tab": r"(?:restore|reopen)\s+(?:the\s+)?(?:last\s+)?(?:closed\s+)?tab",
    "explorer_parent": r"(?:go\s+)?up\s+(?:one\s+)?(?:folder|level)",
    "explorer_properties": r"(?:show|open)\s+(?:the\s+)?properties",
    "new_folder": r"(?:create|make)\s+(?:a\s+)?new\s+folder|new\s+folder",
    "rename": r"rename(?:\s+(?:that|it|this))?",
}
_SHORTCUT = re.compile(
    "^(?:"
    + "|".join(f"(?P<{name}>{rx})" for name, rx in _SHORTCUT_PHRASES.items())
    + ")$",
    re.I,
)
BROWSER_ONLY = frozenset({"find", "back", "forward", "reload", "new_tab", "downloads", "history", "reopen_tab", "browser_address"})
EXPLORER_ONLY = frozenset({"new_folder", "rename", "explorer_address", "explorer_parent", "explorer_properties"})
_SHORTCUT_KEYS = {
    "select_all": ("control", "a"),
    "copy": ("control", "c"),
    "cut": ("control", "x"),
    "paste": ("control", "v"),
    "redo": ("control", "y"),
    "save": ("control", "s"),
    "print": ("control", "p"),
    "open_file": ("control", "o"),
    "address": ("control", "l"),
    "downloads": ("control", "j"),
    "history": ("control", "h"),
    "reopen_tab": ("control", "shift", "t"),
    "explorer_parent": ("alt", "up"),
    "explorer_properties": ("alt", "enter"),
    "browser_address": ("control", "l"),
    "explorer_address": ("control", "l"),
    "new_folder": ("control", "shift", "n"),
    "rename": ("f2",),
}
_BROWSER_NAMES = frozenset(
    {
        "chrome",
        "msedge",
        "edge",
        "arc",
        "zen",
        "zen browser",
        "duckduckgo",
        "librewolf",
        "waterfox",
        "floorp",
        "vivaldi",
        "dia",
        "comet",
        "thorium",
        "yandex",
        "whale",
        "naver whale",
    }
)
_BROWSER_FAMILY = re.compile(
    r"^(?:google\s+chrome|chromium|microsoft\s+edge|mozilla\s+firefox|firefox|brave(?:\s+browser)?|opera)"
    r"(?:\s.*)?$"
)


def browser_window(app: str | None) -> bool:
    """True when `app` (a reported or target app name) is a known web browser."""
    if not isinstance(app, str):
        return False
    name = re.sub(r"\.exe$", "", app.strip().lower()).strip()
    return name in _BROWSER_NAMES or bool(_BROWSER_FAMILY.match(name))


def browser_keys(name: str) -> tuple[str, ...]:
    if name in ("back", "forward"):
        return ("alt", "left" if name == "back" else "right")
    return ("control", {"find": "f", "reload": "r", "new_tab": "t", "undo": "z"}[name])


_REPEAT = re.compile(
    r"^(?:(again|once\s+more|one\s+more\s+time|keep\s+going|keep\s+scrolling|scroll\s+more|more)"
    r"|((?:a\s+)?(?:little|tiny|bit|wee)(?:\s+bit)?\s+more))$",
    re.I,
)


class RequestError(ValueError):
    """A matched command that cannot run here; the message is for the user."""


_LOCATION = r"(?:the )?(center|centre|middle|top left|top right|bottom left|bottom right|top|bottom|left|right)(?: of (?:the )?window)?"
_MOVE = re.compile(r"(?:move(?: (?:the )?(?:mouse|cursor|pointer))? to|hover (?:at|over)) " + _LOCATION)
_DRAG = re.compile(r"drag from " + _LOCATION + r" to " + _LOCATION)


@dataclass(frozen=True)
class Request:
    kind: str  # open | scroll | press | click | type | repeat | move | drag
    text: str = ""  # open: the name; type: the text
    keys: tuple[str, ...] = ()
    dx: int = 0
    dy: int = 0
    button: str = "left"
    count: int = 1
    scale: float = 1.0  # repeat: 1 = again, 0.5 = a little more
    pages: float = 0.0  # scroll: signed pages (down > 0); resolve_action() turns it into pixels of the frame
    locations: tuple[str, ...] = ()


def _literal(s: str) -> str | None:
    s = s.strip()
    if len(s) >= 2 and s[0] == s[-1] and s[0] in "\"'“":
        return s[1:-1]
    if len(s) >= 2 and s[0] == "“" and s[-1] == "”":
        return s[1:-1]
    return None


def interpret(
    text: str,
    *,
    last_scroll: tuple[float, int, int] | None = None,
    now: float | None = None,
    app: str | None = None,
) -> Request | None:
    """The instant command `text` asks for, or None (send it to the model).

    `last_scroll` is (time, dx, dy) of the last scroll that ran in this
    session; "again" and "a little more" match only within 15 s of it.
    `app` is the app input goes to (the target app, else the frontmost app
    the client reports; None: unknown). Find, back, forward, reload and new
    tab match only when it is a known browser (BROWSER_ONLY).
    """
    if (
        not isinstance(text, str)
        or "\n" in text.strip()
        or len(text) > MAX_TYPE_CHARS + 16
    ):
        return None
    # Do this before stripping sentence punctuation: a final dot or ! may
    # belong to the address. Keep multi-part requests on the planner path.
    request = _POLITE.sub("", text.strip())
    if please := _PLEASE_SUFFIX.search(request):
        request = request[: please.start()].rstrip().removesuffix(",")
    request = re.sub(r"^(?:launch|start|open up)\s+", "open ", request, flags=re.I)
    request = re.sub(r"^open\s*,\s*", "open ", request, flags=re.I)
    if match_open := re.fullmatch(r"open\s+(.+)", request, re.I):
        rest = match_open[1]
        quoted = _literal(rest)
        if quoted is not None or not any(c.isspace() for c in rest):
            if link := web_address(quoted or rest):
                return Request("open", text=link)
    s = request.replace("’", "'").rstrip(" .!").strip()
    if not s:
        return None
    low = s.lower()
    # Split the verb on any whitespace run, not just a literal space: pasted
    # or dictated text may carry a tab or nonbreaking space after the verb
    # ("press\tctrl+t"), which must not send the command to the model (#422).
    verb_match = re.match(r"^(\S+)(?:\s+(.*))?$", s, re.S)
    if verb_match is None:
        return None
    verb = verb_match.group(1).lower()
    rest = (verb_match.group(2) or "").strip()

    # Quoted words are text to act on, never a shortcut ("search 'undo'").
    if not any(q in s for q in "\"'“”‘«»"):
        m = _SHORTCUT.match(low.lstrip("¡¿").strip())
        if m and m.lastgroup:
            if m.lastgroup in BROWSER_ONLY and not browser_window(app):
                # Not here, and not as anything else either: "open the find
                # bar" must not become `open "find bar"`.
                return None
            explorer = (
                isinstance(app, str) and app.strip().lower().removesuffix(".exe")
                in {"explorer", "file explorer", "windows explorer"}
            )
            if m.lastgroup == "address" and not (explorer or browser_window(app)):
                return None
            if m.lastgroup in EXPLORER_ONLY and not explorer:
                return None
            keys = _SHORTCUT_KEYS.get(m.lastgroup)
            return Request("press", keys=keys or browser_keys(m.lastgroup))

    if verb == "type" and rest:
        q = _literal(rest)
        if q is not None:
            body = q
        else:
            # Unquoted: literal text only when it does not read like a task
            # ("type a reply to Anna" goes to the model; quote it to type it).
            body = rest
            if _ARTICLE.match(body) or _TASKY.search(body):
                return None
        if (
            not body
            or len(body) > MAX_TYPE_CHARS
            or "\n" in body
            or not body.isprintable()
        ):
            return None
        return Request("type", text=body)

    if verb == "open" and rest:
        name = re.sub(r"^(the|my)\s+", "", rest, flags=re.I).strip().rstrip("?,")
        name = _literal(name) or name
        name = re.sub(r"\s(app|application)$", "", name, flags=re.I).strip()
        name = re.sub(r"\sfolder$", "", name, flags=re.I).strip()
        if (
            not name
            or len(name) > MAX_OPEN_CHARS
            or len(name.split()) > 4
            or not _OPEN_NAME.match(name)
            or _ARTICLE.match(name)
            or _TASKY.search(name)
            or name.lower()
            in {"tab", "window", "it", "this", "that", "up", "a new tab", "new tab"}
        ):
            return None
        return Request("open", text=name)

    m = _SCROLL.match(low)
    if m:
        sign = 1 if m.group(1) == "down" else -1
        notches = DEFAULT_NOTCHES
        if m.group(2):
            notches = int(m.group(2))
            if not 1 <= notches <= MAX_NOTCHES:
                return None
        elif m.group(3):
            word = m.group(3)
            notches = 8 if "lot" in word else DEFAULT_NOTCHES if word == "more" else 1
        return Request("scroll", dy=sign * notches * NOTCH_PX)

    m = _PAGE_SCROLL.match(low)
    if m:
        sign = 1 if m.group(1) == "down" else -1
        if m.group(2):
            return Request("scroll", pages=sign * 0.5)
        n = _NUM.get(m.group(3)) or int(m.group(3))
        if not 1 <= n <= MAX_PAGES:
            return None
        return Request("scroll", pages=float(sign * n))

    m = _PAGE_KEY.match(low)
    if m:
        return Request("scroll", pages=1.0 if m.group(1) == "down" else -1.0)

    if _ANOTHER_PAGE.match(low):
        if last_scroll is not None and now is not None:
            t, dx, dy = last_scroll
            if 0 <= now - t <= REPEAT_WINDOW_S and (dx or dy):
                return Request("repeat", dx=dx, dy=dy)
        if low.startswith("another") and "page" not in low and "screen" not in low:
            return None  # a bare "another" means nothing without a scroll just before
        return Request("scroll", pages=1.0)

    m = _TAB.match(low)
    if m:
        keys = (
            ("control", "tab") if m.group(1) == "next" else ("control", "shift", "tab")
        )
        return Request("press", keys=keys)

    m = _ZOOM.match(low)
    if m:
        return Request("press", keys=("control", "=" if m.group(1) == "in" else "-"))

    if verb == "press" and rest:
        chord = re.sub(r"^(the\s+)", "", rest, flags=re.I)
        chord = re.sub(r"\s(key|keys)$", "", chord, flags=re.I).strip()
        words = chord.replace("+", " ").split()
        if not words or len(words) > 5:
            return None
        keys = read_chord("+".join(words))
        if keys is None:
            return None
        return Request("press", keys=tuple(keys))

    m = _CLICK.match(low)
    if m:
        modifier = m.group(1)
        if modifier == "double":
            return Request("click", count=2)
        if modifier == "right":
            return Request("click", button="right")
        return Request("click")

    # Exact window-relative locations only. Named controls need a fresh frame.
    if match := _MOVE.fullmatch(low):
        return Request("move", locations=match.groups())
    if match := _DRAG.fullmatch(low):
        return Request("drag", locations=match.groups())

    m = _REPEAT.match(low)
    if m and last_scroll is not None and now is not None:
        t, dx, dy = last_scroll
        if 0 <= now - t <= REPEAT_WINDOW_S and (dx or dy):
            return Request("repeat", dx=dx, dy=dy, scale=0.5 if m.group(2) else 1.0)
    return None


def _distance(v: int, k: float) -> int:
    """`v` times `k`, at least one 40 px line, same direction."""
    if not v:
        return 0
    return int(math.copysign(max(40, round(abs(v) * k)), v))


def resolve_action(intent: Request, width: int, height: int, pointer=None) -> dict:
    """Bind the requested action to the selected window."""
    if width <= 0 or height <= 0:
        raise RequestError("no screen frame yet")
    if pointer is not None and not (
        0 <= pointer[0] < width and 0 <= pointer[1] < height
    ):
        pointer = None
    x, y = pointer if pointer is not None else (width // 2, height // 2)
    k = intent.kind
    if k in ("move", "drag"):
        # Keep the pointer away from title bars, borders and resize handles.
        def location(name):
            fx = 0.1 if "left" in name else 0.9 if "right" in name else 0.5
            fy = 0.1 if "top" in name else 0.9 if "bottom" in name else 0.5
            return round((width - 1) * fx), round((height - 1) * fy)
        start = location(intent.locations[0])
        action = dict(op=k, x=start[0], y=start[1])
        if k == "drag":
            end = location(intent.locations[1])
            action.update(x2=end[0], y2=end[1])
        return action
    if k == "scroll":
        dy = intent.dy
        if intent.pages:
            dy = int(
                math.copysign(
                    max(NOTCH_PX, round(abs(intent.pages) * height * PAGE_FRACTION)),
                    intent.pages,
                )
            )
        return dict(op="scroll", x=x, y=y, dy=dy)
    if k == "repeat":
        return dict(op="scroll", x=x, y=y, dy=_distance(intent.dy, intent.scale))
    if k == "press":
        return dict(op="press", keys="+".join(intent.keys))
    if k == "type":
        return dict(op="type", text=intent.text)
    if k == "open":
        if error := reject_address(intent.text):
            raise RequestError(error)
        if len(intent.text) > MAX_LINK_CHARS:
            raise RequestError("Address too long")
        return dict(op="open", text=intent.text)
    if k == "click":
        if pointer is None:
            raise RequestError(
                "Point inside the selected window before asking to click."
            )
        return dict(op="click", x=x, y=y, button=intent.button, count=intent.count)
    raise RequestError("Unknown command")

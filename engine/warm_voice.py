"""Persistent, private whisper.cpp transcription over JSON Lines on stdin/stdout.

The caller sends one {"language":"en"} config line to load the installed
per-user model, then sends {"wave": base64_wav, "preview": bool} lines.
No network listener, subprocess, temporary audio file, or package dependency is
used. ABI declarations are pinned to whisper.cpp release b5907.
"""
from __future__ import annotations

import array
import base64
import ctypes
import io
import json
import os
import sys
import wave
from pathlib import Path


MAX_WAV_BYTES = 8 * 1024 * 1024
MAX_SECONDS = 90
SAMPLE_RATE = 16000


class NativeError(RuntimeError):
    pass


class _Heads(ctypes.Structure):
    _fields_ = [("n_heads", ctypes.c_size_t), ("heads", ctypes.c_void_p)]


class _ContextParams(ctypes.Structure):
    _fields_ = [
        ("use_gpu", ctypes.c_bool),
        ("flash_attn", ctypes.c_bool),
        ("gpu_device", ctypes.c_int),
        ("dtw_token_timestamps", ctypes.c_bool),
        ("dtw_aheads_preset", ctypes.c_int),
        ("dtw_n_top", ctypes.c_int),
        ("dtw_aheads", _Heads),
        ("dtw_mem_size", ctypes.c_size_t),
    ]


class _Greedy(ctypes.Structure):
    _fields_ = [("best_of", ctypes.c_int)]


class _Beam(ctypes.Structure):
    _fields_ = [("beam_size", ctypes.c_int), ("patience", ctypes.c_float)]


class _VadParams(ctypes.Structure):
    _fields_ = [
        ("threshold", ctypes.c_float),
        ("min_speech_duration_ms", ctypes.c_int),
        ("min_silence_duration_ms", ctypes.c_int),
        ("max_speech_duration_s", ctypes.c_float),
        ("speech_pad_ms", ctypes.c_int),
        ("samples_overlap", ctypes.c_float),
    ]


# Field order and native alignment from whisper.h at whisper.cpp b5907.
# Callback slots are void pointers here: defaults are null and stay null.
class _FullParams(ctypes.Structure):
    _fields_ = [
        ("strategy", ctypes.c_int),
        ("n_threads", ctypes.c_int),
        ("n_max_text_ctx", ctypes.c_int),
        ("offset_ms", ctypes.c_int),
        ("duration_ms", ctypes.c_int),
        ("translate", ctypes.c_bool),
        ("no_context", ctypes.c_bool),
        ("no_timestamps", ctypes.c_bool),
        ("single_segment", ctypes.c_bool),
        ("print_special", ctypes.c_bool),
        ("print_progress", ctypes.c_bool),
        ("print_realtime", ctypes.c_bool),
        ("print_timestamps", ctypes.c_bool),
        ("token_timestamps", ctypes.c_bool),
        ("thold_pt", ctypes.c_float),
        ("thold_ptsum", ctypes.c_float),
        ("max_len", ctypes.c_int),
        ("split_on_word", ctypes.c_bool),
        ("max_tokens", ctypes.c_int),
        ("debug_mode", ctypes.c_bool),
        ("audio_ctx", ctypes.c_int),
        ("tdrz_enable", ctypes.c_bool),
        ("suppress_regex", ctypes.c_char_p),
        ("initial_prompt", ctypes.c_char_p),
        ("carry_initial_prompt", ctypes.c_bool),
        ("prompt_tokens", ctypes.POINTER(ctypes.c_int32)),
        ("prompt_n_tokens", ctypes.c_int),
        ("language", ctypes.c_char_p),
        ("detect_language", ctypes.c_bool),
        ("suppress_blank", ctypes.c_bool),
        ("suppress_nst", ctypes.c_bool),
        ("temperature", ctypes.c_float),
        ("max_initial_ts", ctypes.c_float),
        ("length_penalty", ctypes.c_float),
        ("temperature_inc", ctypes.c_float),
        ("entropy_thold", ctypes.c_float),
        ("logprob_thold", ctypes.c_float),
        ("no_speech_thold", ctypes.c_float),
        ("greedy", _Greedy),
        ("beam_search", _Beam),
        ("new_segment_callback", ctypes.c_void_p),
        ("new_segment_callback_user_data", ctypes.c_void_p),
        ("progress_callback", ctypes.c_void_p),
        ("progress_callback_user_data", ctypes.c_void_p),
        ("encoder_begin_callback", ctypes.c_void_p),
        ("encoder_begin_callback_user_data", ctypes.c_void_p),
        ("abort_callback", ctypes.c_void_p),
        ("abort_callback_user_data", ctypes.c_void_p),
        ("logits_filter_callback", ctypes.c_void_p),
        ("logits_filter_callback_user_data", ctypes.c_void_p),
        ("grammar_rules", ctypes.c_void_p),
        ("n_grammar_rules", ctypes.c_size_t),
        ("i_start_rule", ctypes.c_size_t),
        ("grammar_penalty", ctypes.c_float),
        ("vad", ctypes.c_bool),
        ("vad_model_path", ctypes.c_char_p),
        ("vad_params", _VadParams),
    ]


def _samples_from_wav(encoded: str) -> tuple[ctypes.Array, int]:
    try:
        raw = base64.b64decode(encoded, validate=True)
    except (ValueError, TypeError) as exc:
        raise ValueError("wave must be valid base64") from exc
    if not raw or len(raw) > MAX_WAV_BYTES:
        raise ValueError("wave size is outside the supported range")
    try:
        with wave.open(io.BytesIO(raw), "rb") as stream:
            if stream.getcomptype() != "NONE" or stream.getsampwidth() != 2:
                raise ValueError("wave must be uncompressed 16-bit PCM")
            if stream.getframerate() != SAMPLE_RATE:
                raise ValueError("wave sample rate must be 16000 Hz")
            channels = stream.getnchannels()
            if channels not in (1, 2):
                raise ValueError("wave must have one or two channels")
            count = stream.getnframes()
            if count < 1 or count > SAMPLE_RATE * MAX_SECONDS:
                raise ValueError("wave duration is outside the supported range")
            pcm = stream.readframes(count)
    except (wave.Error, EOFError) as exc:
        raise ValueError("wave is not a readable WAV file") from exc
    width = channels * 2
    actual_frames = len(pcm) // width
    if actual_frames != count:
        raise ValueError("wave data is truncated")
    # wave.readframes returns PCM in native byte order. Stream into one packed
    # float buffer instead of building a tuple of Python ints and another of
    # float arguments before copying them into the whisper.cpp input array.
    values = memoryview(pcm).cast("h")
    if channels == 1:
        floats = array.array("f", (v / 32768.0 for v in values))
    else:
        it = iter(values)
        floats = array.array("f", ((left + right) / 65536.0 for left, right in zip(it, it)))
    # from_buffer holds the backing array alive for as long as ctypes needs it.
    return (ctypes.c_float * count).from_buffer(floats), count


class Whisper:
    def __init__(self, language: str) -> None:
        if os.name != "nt":
            raise NativeError("the installed whisper.cpp helper is available on Windows")
        if not language or not language.isascii() or not language.isalpha() or len(language) > 8:
            raise ValueError("language must be a short language code")
        language = language.lower()
        local = os.environ.get("LOCALAPPDATA")
        if not local:
            raise NativeError("LOCALAPPDATA is unavailable")
        self.folder = Path(local) / "Halodive" / "voice"
        model_name = "base.en.bin" if language == "en" else "base.bin"
        model = self.folder / model_name
        library = self.folder / "whisper.dll"
        backend = self.folder / "ggml.dll"
        if not model.is_file() or not library.is_file() or not backend.is_file():
            raise NativeError("the installed local whisper model or library is missing")
        try:
            self._dll_directory = os.add_dll_directory(str(self.folder))
            self.ggml = ctypes.CDLL(str(backend))
            self.ggml.ggml_backend_load_all_from_path.argtypes = [ctypes.c_char_p]
            self.ggml.ggml_backend_load_all_from_path.restype = None
            self._old_cwd = os.getcwd()
            os.chdir(str(self.folder))
            self.ggml.ggml_backend_load_all_from_path(b".")
            self.dll = ctypes.CDLL(str(library))
        except (OSError, AttributeError) as exc:
            raise NativeError("the installed whisper.cpp library could not be loaded") from exc

        self.dll.whisper_context_default_params_by_ref.argtypes = []
        self.dll.whisper_context_default_params_by_ref.restype = ctypes.POINTER(_ContextParams)
        self.dll.whisper_free_context_params.argtypes = [ctypes.POINTER(_ContextParams)]
        self.dll.whisper_free_context_params.restype = None
        self.dll.whisper_init_from_file_with_params.argtypes = [ctypes.c_char_p, _ContextParams]
        self.dll.whisper_init_from_file_with_params.restype = ctypes.c_void_p
        self.dll.whisper_free.argtypes = [ctypes.c_void_p]
        self.dll.whisper_free.restype = None
        self.dll.whisper_full_default_params_by_ref.argtypes = [ctypes.c_int]
        self.dll.whisper_full_default_params_by_ref.restype = ctypes.POINTER(_FullParams)
        self.dll.whisper_free_params.argtypes = [ctypes.POINTER(_FullParams)]
        self.dll.whisper_free_params.restype = None
        self.dll.whisper_full.argtypes = [ctypes.c_void_p, _FullParams, ctypes.POINTER(ctypes.c_float), ctypes.c_int]
        self.dll.whisper_full.restype = ctypes.c_int
        self.dll.whisper_full_n_segments.argtypes = [ctypes.c_void_p]
        self.dll.whisper_full_n_segments.restype = ctypes.c_int
        self.dll.whisper_full_get_segment_text.argtypes = [ctypes.c_void_p, ctypes.c_int]
        self.dll.whisper_full_get_segment_text.restype = ctypes.c_char_p

        # The helper owns its process, so loading this user-selected asset by
        # its ASCII basename avoids Windows narrow-path encoding surprises.
        os.chdir(str(self.folder))
        context_params = self.dll.whisper_context_default_params_by_ref()
        if not context_params:
            os.chdir(self._old_cwd)
            raise NativeError("whisper.cpp could not create model settings")
        context_params.contents.use_gpu = False
        try:
            self.context = self.dll.whisper_init_from_file_with_params(model_name.encode("ascii"), context_params.contents)
        finally:
            self.dll.whisper_free_context_params(context_params)
            os.chdir(self._old_cwd)
        if not self.context:
            self._dll_directory.close()
            raise NativeError("whisper.cpp could not load the installed model")

        params = self.dll.whisper_full_default_params_by_ref(0)  # greedy
        if not params:
            self.dll.whisper_free(self.context)
            self.context = None
            self._dll_directory.close()
            raise NativeError("whisper.cpp could not create decode settings")
        self.params = params.contents
        self.params.n_threads = max(1, min(4, os.cpu_count() or 4))
        self.params.no_timestamps = True
        self.params.print_progress = False
        self.params.print_realtime = False
        self.params.print_timestamps = False
        self.params.print_special = False
        self.params.language = language.encode("ascii")
        self._language = self.params.language
        self._params_pointer = params

    def transcribe(self, encoded: str, preview: bool = False) -> str:
        samples, count = _samples_from_wav(encoded)
        # Avoid processing a full 30-second encoder window for short requests.
        frames = (count + 319) // 320
        # A second of right padding keeps the end of the phrase available
        # without encoding several seconds of extra silence on every pause.
        context = max(256, ((frames + 64 + 31) // 32) * 32)
        self.params.audio_ctx = context if context < 1500 else 0
        self.params.n_threads = min(3 if preview else 6, os.cpu_count() or 4)
        self.params.no_context = True
        self.params.temperature_inc = 0.0
        result = self.dll.whisper_full(self.context, self.params, samples, count)
        if result != 0:
            raise NativeError("whisper.cpp could not transcribe the clip")
        pieces = []
        for index in range(self.dll.whisper_full_n_segments(self.context)):
            value = self.dll.whisper_full_get_segment_text(self.context, index)
            if value:
                pieces.append(value.decode("utf-8", errors="replace"))
        return "".join(pieces).strip()

    def close(self) -> None:
        if getattr(self, "context", None):
            self.dll.whisper_free(self.context)
            self.context = None
        if getattr(self, "_params_pointer", None):
            self.dll.whisper_free_params(self._params_pointer)
            self._params_pointer = None
        directory = getattr(self, "_dll_directory", None)
        if directory:
            directory.close()


def _emit(value: dict[str, object]) -> None:
    sys.stdout.write(json.dumps(value, ensure_ascii=False, separators=(",", ":")) + "\n")
    sys.stdout.flush()


def main() -> int:
    first = sys.stdin.readline()
    if not first:
        return 0
    try:
        config = json.loads(first)
        if not isinstance(config, dict) or set(config) != {"language"}:
            raise ValueError("first input must configure the language")
        whisper = Whisper(config["language"])
    except Exception as exc:
        _emit({"error": True, "message": str(exc)[:240]})
        return 1
    _emit({"ready": True})
    try:
        for line in sys.stdin:
            try:
                request = json.loads(line)
                if not isinstance(request, dict) or set(request) - {"wave", "preview"} or "wave" not in request:
                    raise ValueError("expected wave and optional preview")
                if "preview" in request and not isinstance(request["preview"], bool):
                    raise ValueError("preview must be true or false")
                text = whisper.transcribe(request["wave"], request.get("preview", False))
                _emit({"text": text})
            except Exception:
                _emit({"error": True})
    finally:
        whisper.close()
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except KeyboardInterrupt:
        raise SystemExit(130)

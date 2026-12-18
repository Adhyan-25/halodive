import asyncio
import sys
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
from intent import WindowsDecider, VoicePipeline, evaluate
from halodive.providers.openrouter import LiveRouter, OpenRouterProvider
from halodive.providers.base import ProviderError


def test_partial_decisions():
    gate = VoicePipeline(None, WindowsDecider())
    for text, boundary, stable, expected in (
        ("find the first field", True, False, True),
        ("please find the first field", False, True, True),
        ("describe the website in one sentence", True, False, True),
        ("find the first field", False, False, False),
        ("find the label for", True, False, False),
        ("send the first email", True, True, False),
        ("type the following text", True, True, False),
        ("do not click the first item", True, True, False),
    ):
        sample = dict(text=text, boundary=boundary, stable=stable)
        assert asyncio.run(evaluate(gate, sample)) == expected


def test_stream_never_replays_a_partial_turn():
    async def run(partial):
        routed = []
        async def provider(self, messages, **kwargs):
            routed.append(self.vendor)
            if self.vendor == "ollama":
                assert not self._key
                yield "say local"
                return
            if partial:
                yield "click 10 10\n"
            raise ProviderError("test connection interrupted")
        with patch("halodive.providers.openai_compatible.OpenAICompatibleProvider.stream", provider):
            router = LiveRouter("fixture", "mock", "https://openrouter.ai/api/v1")
            events = []
            try:
                async for event in router.stream([]):
                    events.append(event)
            except ProviderError:
                assert partial
        assert routed == (["openrouter"] if partial else ["openrouter", "ollama"])
        assert events == (["click 10 10\n"] if partial else ["say local"])
    asyncio.run(run(False))
    asyncio.run(run(True))

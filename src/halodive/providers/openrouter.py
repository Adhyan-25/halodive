"""OpenRouter: one key, most models. Any model id OpenRouter lists works,
e.g. openrouter:google/gemini-3.1-flash-lite or openrouter:qwen/qwen2.5-vl-72b-instruct."""

from __future__ import annotations

from typing import Sequence

from .base import Frame, Message, ProviderError
from .openai_compatible import OpenAICompatibleProvider


class OpenRouterProvider(OpenAICompatibleProvider):
    vendor = "openrouter"

    def headers(self) -> dict[str, str]:
        if not self._key:
            raise ProviderError("no OpenRouter API key (set OPENROUTER_API_KEY)")
        h = super().headers()
        h["x-title"] = "Halodive"
        return h

    def payload(self, messages: list[Message], images: Sequence[Frame], max_tokens: int) -> dict:
        p = super().payload(messages, images, max_tokens)
        # Keep latency low: no reasoning tokens unless the model requires them.
        p["reasoning"] = {"enabled": False}
        p["usage"] = {"include": True}
        return p


class LiveRouter(OpenRouterProvider):
    """A second planner can only take over before the first streamed token."""

    async def stream(self, messages, **options):
        started = False
        limit = getattr(self, "router_limit", None)
        try:
            if limit and limit.blocked(self.model):
                raise ProviderError("Cloud preview paused.")
            async for token in super().stream(messages, **options):
                if token:
                    started = True
                    yield token
            if started:
                return
        except (ProviderError, TimeoutError, OSError) as exc:
            if limit and str(exc).startswith("HTTP 429 "):
                limit.pause(self.model)
            if started:
                raise
        local = OpenAICompatibleProvider(
            getattr(self, "local_vision", "qwen3-vl:2b"), None, "http://127.0.0.1:11434/v1", vendor="ollama", think_off=True
        )
        async for token in local.stream(messages, **options):
            self.timing = local.timing
            yield token


async def list_models(base_url: str = "https://openrouter.ai/api/v1") -> list[dict]:
    """Public model list (no key needed)."""
    from ._http import client

    resp = await client(base_url).get(f"{base_url}/models")
    resp.raise_for_status()
    return resp.json().get("data", [])


def create(model: str, config) -> OpenRouterProvider:
    provider = LiveRouter if getattr(config, "desktop_live", False) else OpenRouterProvider
    result = provider(model, config.api_key("openrouter"), config.base_url("openrouter"))
    result.router_limit = getattr(config, "router_limit", None)
    local = getattr(config, "desktop_vision", None)
    if local in ("qwen3-vl:2b", "qwen3-vl:4b", "qwen3-vl:8b"):
        result.local_vision = local
    return result

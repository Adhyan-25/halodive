"""Read-only early inference. No desktop, shell or input bindings."""
import json
import sys

from decider import instant, simple_question
from planner import next_step


if __name__ == "__main__":
    try:
        request = json.loads(sys.stdin.buffer.readline())
        image = request.pop("image")
        text = request["text"]
        if instant(text) is not None or (request.get("quickQuestions") and simple_question(text)):
            print("null", flush=True)
            sys.exit(0)
        # A changing transcript must not queue expensive, obsolete local jobs
        # when the cloud is slow. The final request owns the fallback.
        request["partial"] = True
        print(json.dumps(next_step(request, image, [])), flush=True)
    except Exception:
        # The normal planner handles failures using the final request.
        print("null", flush=True)

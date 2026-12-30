"""Offline model fixture. No real credentials, documents or model calls."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
from threading import Lock
from time import monotonic_ns
import pymupdf

calls = Lock()

for index in (1, 2):
    doc = pymupdf.open()
    page = doc.new_page()
    page.insert_text((60, 90), f"Observations of the night sky: paper {index}", fontsize=20)
    page.insert_textbox((60, 145, 525, 700), (
        f"This is example paper number {index}. "
        "We observed stars in the night sky and compared their positions over time. "
        "The telescope was calibrated before each observation. "
        "We recorded the results and discussed the measurement uncertainty. "
    ) * 6, fontsize=12)
    doc.save(f"论文 {index}.pdf")
    doc.close()


class Handler(BaseHTTPRequestHandler):
    def do_POST(self):
        if self.path != "/v1/chat/completions" or self.headers.get("Authorization") != "Bearer test-only-dummy-token":
            self.send_error(401)
            return
        request = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if "multilingual terminologist" in str(request.get("messages", "")):
            Path("leak.log").touch()
        if "夜空穹顶" in str(request.get("messages", "")):
            Path("reuse.log").touch()
        assert request["model"] == "fixture-model"
        with calls:
            first = not Path("calls.log").exists()
            with open("calls.log", "a", encoding="ascii") as log:
                print(monotonic_ns(), file=log)
        if first:
            self.send_response(429)
            self.send_header("Retry-After", "1")
            self.send_header("Content-Length", "0")
            self.end_headers()
            return
        content = "我们观测了夜空中恒星的位置，记录了结果并讨论测量误差。"
        message = request["messages"][-1]["content"]
        if "json" in message.lower():
            content = json.dumps([{"id": i, "output": content, "translation": content} for i in range(6)])
        body = json.dumps({
            "id": "fixture", "object": "chat.completion", "created": 1, "model": "fixture-model",
            "choices": [{"index": 0, "finish_reason": "stop", "message": {"role": "assistant", "content": content}}],
            "usage": {"prompt_tokens": 40, "completion_tokens": 20, "total_tokens": 60}
        }).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)


server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
print(server.server_port, flush=True)
server.serve_forever()

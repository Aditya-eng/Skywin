# Scripted OpenAI-compatible model for an end-to-end smoke test. Turn 1: fill the "Name" box and
# press "Send" (which needs review). Turn 2: done.
import json, re, sys
from http.server import BaseHTTPRequestHandler, HTTPServer

LOG = sys.argv[1]

def sse(chunks):
    return "".join("data: " + json.dumps(c) + "\n\n" for c in chunks) + "data: [DONE]\n\n"

def call(i, cid, name, args):
    return {"choices": [{"delta": {"tool_calls": [{"index": i, "id": cid, "function": {"name": name, "arguments": json.dumps(args)}}]}}]}

class H(BaseHTTPRequestHandler):
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        msgs = body["messages"]
        with open(LOG, "a", encoding="utf-8") as f:
            f.write(json.dumps({"n_messages": len(msgs), "last_user": [m for m in msgs if m["role"] == "user"][-1]["content"] if any(m["role"]=="user" for m in msgs) else None, "tools": [m.get("content") for m in msgs if m["role"] == "tool"]}, ensure_ascii=False) + "\n")
        tool_turns = sum(1 for m in msgs if m["role"] == "tool")
        if tool_turns == 0:
            text = msgs[1]["content"] if isinstance(msgs[1]["content"], str) else msgs[1]["content"][0]["text"]
            edit = re.search(r'#(\d+) edit "Name"', text)
            send = re.search(r'#(\d+) button "Send"', text)
            chunks = [{"choices": [{"delta": {"content": "Filling in the name, then sending."}}]}]
            if edit: chunks.append(call(0, "c1", "set_value", {"id": int(edit.group(1)), "text": "Skywin was here"}))
            if send: chunks.append(call(1, "c2", "invoke", {"id": int(send.group(1))}))
            chunks.append({"choices": [{"delta": {}, "finish_reason": "tool_calls"}]})
        else:
            chunks = [call(0, "c3", "done", {"summary": "Filled the name and sent it."}), {"choices": [{"delta": {}, "finish_reason": "tool_calls"}]}]
        data = sse(chunks).encode()
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)
    def log_message(self, *a): pass

HTTPServer(("127.0.0.1", 18080), H).serve_forever()

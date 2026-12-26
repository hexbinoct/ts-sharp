"""Times language servers from the point of view of an editor: starts each one, opens a file, types, and asks.

    python scripts/bench_lsp.py --server tsgo=PATH --server tssharp=PATH --project DIR --file src/compiler/program.ts
        [--rounds 3] [--edits 30] [--pause 0.05] [--idle 40] [--hover createProgram] [--references NAME] [--json OUT]

A server is a program that takes "--lsp --stdio". The servers take turns, a new process each time, so that a machine that
gets slower or faster meanwhile affects all of them. DIR is not written to. Prints, for each operation, the median, the 95th
percentile and the maximum over all rounds (docs/M8.md 5.3 has the goals), and notes answers that differ between the servers.

On a machine that does other things, too, the numbers mean little: run it alone.
"""
import argparse
import json
import math
import os
import queue
import re
import statistics
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from bench_gc import GCTRACE, Sampler  # noqa: E402


class Server:
    def __init__(self, exe, root, environment=None, log=None):
        self.start = time.perf_counter()
        self.process = subprocess.Popen([exe, "--lsp", "--stdio"], cwd=root, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        stderr=log or subprocess.DEVNULL, env={**os.environ, **(environment or {})})
        self.answers = queue.Queue()
        self.next_id = 0
        self.writing = threading.Lock()
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        out = self.process.stdout
        while True:
            length = 0
            while (line := out.readline()) not in (b"\r\n", b""):
                name, _, value = line.partition(b":")
                if name.lower() == b"content-length":
                    length = int(value)
            if not length:
                self.answers.put((None, None, time.perf_counter()))
                return
            data = out.read(length)
            now = time.perf_counter()
            message = json.loads(data)
            if "method" not in message:
                self.answers.put((message["id"], message, now))
            elif "id" in message:
                # An editor without settings of its own.
                items = message["params"]["items"] if message["method"] == "workspace/configuration" else None
                self.send({"id": message["id"], "result": items and [None] * len(items)})

    def send(self, message):
        data = json.dumps({"jsonrpc": "2.0", **message}).encode()
        with self.writing:
            self.process.stdin.write(b"Content-Length: %d\r\n\r\n%b" % (len(data), data))
            self.process.stdin.flush()

    def notify(self, method, params):
        self.send({"method": method, **({} if params is None else {"params": params})})

    def ask(self, method, params, since=None):
        """The result, and the milliseconds since the request was sent (or since another time)."""
        self.next_id += 1
        since = since or time.perf_counter()
        self.send({"id": self.next_id, "method": method, **({} if params is None else {"params": params})})
        answered, message, now = self.answers.get(timeout=300)
        if answered != self.next_id:
            sys.exit(f"{method}: the server has ended")
        if "error" in message:
            sys.exit(f"{method}: {message['error']}")
        return message["result"], (now - since) * 1000

    def ask_both(self, first, second, pause):
        """Two questions (method, params), the second one so many seconds after the first. The milliseconds until each answer since its question."""
        sent = {}
        for method, params in (first, second):
            if sent:
                time.sleep(pause)
            self.next_id += 1
            sent[self.next_id] = time.perf_counter()
            self.send({"id": self.next_id, "method": method, "params": params})
        took = {}
        while len(took) < 2:
            answered, message, now = self.answers.get(timeout=300)
            if answered not in sent or "error" in message:
                sys.exit(f"{first[0]}, {second[0]}: {message}")
            took[answered] = (now - sent[answered]) * 1000
        return [took[number] for number in sorted(took)]

    def memory(self):
        """In MB."""
        pid = self.process.pid
        try:
            status = Path(f"/proc/{pid}/status").read_text()
            return int(re.search(r"VmRSS:\s+(\d+)", status)[1]) / 1024
        except FileNotFoundError:
            return int(subprocess.check_output(["ps", "-o", "rss=", "-p", str(pid)])) / 1024

    def close(self):
        self.ask("shutdown", None)
        self.notify("exit", None)
        self.process.wait(timeout=10)


CAPABILITIES = {
    "workspace": {"configuration": True, "workspaceFolders": True, "didChangeWatchedFiles": {"dynamicRegistration": True},
                  "diagnostics": {"refreshSupport": False}},
    "textDocument": {"hover": {"contentFormat": ["markdown", "plaintext"]}, "diagnostic": {"relatedInformation": True},
                     # As VS Code. Without the defaults, a list is three times as large.
                     "completion": {"completionItem": {"snippetSupport": True, "commitCharactersSupport": True, "labelDetailsSupport": True,
                                                       "insertReplaceSupport": True, "resolveSupport": {"properties": ["documentation", "detail", "additionalTextEdits"]}},
                                    "completionList": {"itemDefaults": ["commitCharacters", "editRange", "insertTextFormat", "insertTextMode", "data"]}}},
    "general": {"positionEncodings": ["utf-16"]},
}


class Memory:
    """The resident memory of a process over time, in MB."""

    def __init__(self, pid):
        self.sampler = Sampler(0.01)
        self.sampler.start(pid)
        self.begin = 0

    def phase(self):
        """Average and maximum since the last call."""
        values = [rss for _, rss in self.sampler.samples[self.begin:]]
        self.begin += len(values)
        return statistics.mean(values) / 2**20, max(values) / 2**20


# A line of TSGC_STATS=2, src/TsSharp.Gc.
TSGC = re.compile(r"^GC \d+( \(.*?\))?: ([\d.]+) ms \(.*?at (\d+) ms", re.M)


def collections(environment, log, idle_from, add):
    """The collections of the server, if it tells: tssharp of the branch with GcExperiment.cs, or with our own collector and TSGC_STATS=2,
    or tsgo with GODEBUG=gctrace=1."""
    if "TSGC_STATS" in environment:
        log.seek(0)
        text = log.read().decode(errors="replace")
        if environment.get("KEEP_LOG"):
            Path(environment["KEEP_LOG"]).write_text(text)
        found = TSGC.findall(text)
        add("collections", len(found))
        add("collections, partial", sum("new" in kind for kind, _, _ in found))
        add("collections, given up", sum("given up" in kind for kind, _, _ in found))
        add("all pauses, sum", sum(float(ms) for _, ms, _ in found))
        for _, ms, at in found:
            if float(at) / 1000 < idle_from:
                add("each pause (none in idle time)", float(ms))
        return
    if stats := environment.get("TSSHARP_GC_STATS"):
        lines = [json.loads(line) for line in Path(stats).read_text().splitlines()]
        Path(stats).unlink()
        add("collections", lines[-1]["gen0"])
        add("all pauses, sum", lines[-1]["pause_ms"])
        for c in lines[:-1]:
            if c.get("t", 0) < idle_from:
                add("each pause (none in idle time)", c["longest_ms"])
    elif log:
        log.seek(0)
        found = [m for m in GCTRACE.finditer(log.read().decode(errors="replace"))]
        add("collections", len(found))
        add("all pauses, sum", sum(float(m[3]) + float(m[5]) for m in found))
        for m in found:
            if float(m[2]) < idle_from:
                add("each pause (none in idle time)", max(float(m[3]), float(m[5])))


def run(exe, args, environment, add):
    """One session of an editor. Reports numbers to add(operation, value), and returns the answers."""
    log = tempfile.TemporaryFile() if "GODEBUG" in environment or "TSGC_STATS" in environment else None
    root = Path(args.project).resolve()
    path = root / args.file
    text = path.read_text(encoding="utf-8")
    uri = path.as_uri()
    document = {"uri": uri}

    def position(name):
        # Of a declaration, if there is one.
        found = re.search(rf"\b(?:function|const|let|class|interface|type) ({re.escape(name)})\b", text) or re.search(rf"\b({re.escape(name)})\b", text)
        before = text[:found.start(1)]
        return {"line": before.count("\n"), "character": len(before) - before.rfind("\n") - 1}

    server = Server(exe, root, environment, log)
    memory = Memory(server.process.pid) if args.memory else None
    initialize = {"processId": os.getpid(), "rootUri": root.as_uri(), "capabilities": CAPABILITIES,
                  "workspaceFolders": [{"uri": root.as_uri(), "name": root.name}]}
    result, took = server.ask("initialize", initialize, server.start)
    offers = result["capabilities"]
    add("start to initialize", took)
    server.notify("initialized", {})

    opened = time.perf_counter()
    server.notify("textDocument/didOpen", {"textDocument": {"uri": uri, "languageId": "typescript", "version": 1, "text": text}})
    hover = {"textDocument": document, "position": position(args.hover)}
    answers = {}
    answers["hover"], took = server.ask("textDocument/hover", hover, opened)
    add("open to first hover", took)
    answers["diagnostics"], took = server.ask("textDocument/diagnostic", {"textDocument": document})
    add("first diagnostics", took)
    for _ in range(args.edits):
        add("hover, nothing changed", server.ask("textDocument/hover", hover)[1])
    if memory:
        add("memory while loading, peak, MB", memory.phase()[1])

    # Types a new statement at the end of the file, letter by letter, and deletes it again.
    version = 1
    line = text.count("\n")
    typed = 0
    word = "const benchValue = 1;"

    def edit():
        nonlocal version, typed
        version += 1
        if typed < len(word):
            start = end = typed
            new = word[typed]
            typed += 1
        else:
            start, end, new, typed = 0, typed, "", 0
        changed = time.perf_counter()
        server.notify("textDocument/didChange", {
            "textDocument": {"uri": uri, "version": version},
            "contentChanges": [{"range": {"start": {"line": line, "character": start}, "end": {"line": line, "character": end}}, "text": new}]})
        return changed

    last_line = text[text.rfind("\n") + 1:]
    if last_line:
        sys.exit(f"{path} must end with a line break")
    for _ in range(args.edits):
        add("edit to hover", server.ask("textDocument/hover", hover, edit())[1])
        time.sleep(args.pause)
    if "completionProvider" in offers:
        for _ in range(args.edits):
            edit()
            changed = edit()
            result, took = server.ask("textDocument/completion", {"textDocument": document, "position": {"line": line, "character": typed}}, changed)
            add("edit to completion", took)
            time.sleep(args.pause)
    for _ in range(args.edits):
        add("edit to diagnostics", server.ask("textDocument/diagnostic", {"textDocument": document}, edit())[1])
        time.sleep(args.pause)
    # What an editor asks for after each letter, at the same time.
    for _ in range(args.edits):
        changed = edit()
        server.ask("textDocument/hover", hover, changed)
        add("edit to hover, then diagnostics", server.ask("textDocument/diagnostic", {"textDocument": document}, changed)[1])
        time.sleep(args.pause)
    # What VS Code does: it asks for the errors with each letter, and for completions 10 ms after it (editor.quickSuggestionsDelay).
    if "completionProvider" in offers:
        for _ in range(args.edits):
            edit()
            here = {"textDocument": document, "position": {"line": line, "character": typed}}
            errors, completion = server.ask_both(("textDocument/diagnostic", {"textDocument": document}), ("textDocument/completion", here), 0.01)
            add("as VS Code: completion", completion)
            add("as VS Code: diagnostics", errors)
            time.sleep(args.pause)

    if memory:
        average, peak = memory.phase()
        add("memory while typing, average, MB", average)
        add("memory while typing, peak, MB", peak)
    if "referencesProvider" in offers:
        references = {"textDocument": document, "position": position(args.references or args.hover), "context": {"includeDeclaration": True}}
        answers["references"], took = server.ask("textDocument/references", references)
        add("references, first", took)
        for _ in range(5):
            add("references, again", server.ask("textDocument/references", references)[1])
    add("memory after the edits, MB", server.memory())
    if memory and "referencesProvider" in offers:
        add("memory with references, peak, MB", memory.phase()[1])
    idle_from = time.perf_counter() - server.start
    if args.idle:
        time.sleep(args.idle)
        add(f"memory after {args.idle:g} s without a request, MB", server.memory())
        add("the first hover after that", server.ask("textDocument/hover", hover)[1])
    server.close()
    collections(environment, log, idle_from, add)
    return answers


def comparable(answers):
    """Without what may be in any order."""
    return {name: sorted(json.dumps(item, sort_keys=True) for item in (value if isinstance(value, list) else [value]))
            for name, value in answers.items()}


def percentile(values, p):
    return sorted(values)[max(0, math.ceil(len(values) * p) - 1)]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--server", action="append", required=True, metavar="NAME=PATH")
    parser.add_argument("--project", required=True)
    parser.add_argument("--file", required=True, help="relative to the project")
    parser.add_argument("--hover", default="createProgram", help="an identifier of the file")
    parser.add_argument("--references", help="another one; the same if not given")
    parser.add_argument("--rounds", type=int, default=3)
    parser.add_argument("--edits", type=int, default=30, help="for each operation")
    parser.add_argument("--pause", type=float, default=0.05, help="seconds between edits")
    parser.add_argument("--idle", type=float, default=40, help="seconds without a request before memory is measured again")
    parser.add_argument("--env", action="append", default=[], metavar="NAME:VARIABLE=VALUE", help="an environment variable for one of the servers. "
                        "GODEBUG=gctrace=1 (tsgo) or TSSHARP_GC_STATS=FILE and TSSHARP_GC_LOG_MS=1 (tssharp of an experimental branch) adds pauses")
    parser.add_argument("--memory", action="store_true", help="memory over time, too (Linux)")
    parser.add_argument("--json", help="writes all numbers")
    args = parser.parse_args()

    servers = [(name, str(Path(exe).resolve())) for name, exe in (server.split("=", 1) for server in args.server)]
    environments = {name: {} for name, _ in servers}
    for setting in args.env:
        name, _, variable = setting.partition(":")
        environments[name].update([variable.split("=", 1)])
    numbers = {}
    answers = {}
    for round_number in range(args.rounds):
        # Each server is first as often as the others.
        turn = round_number % len(servers)
        for name, exe in servers[turn:] + servers[:turn]:
            print(f"round {round_number + 1}: {name}", file=sys.stderr)
            answer = run(exe, args, environments[name], lambda operation, value, name=name: numbers.setdefault(operation, {}).setdefault(name, []).append(value))
            answers[name] = comparable(answer)

    width = max(map(len, numbers)) + 2
    print(f"{'p50 / p95 / max, ms':{width}}" + "".join(f"{name:>28}" for name, _ in servers))
    for operation, values in numbers.items():
        row = ""
        for name, _ in servers:
            v = values.get(name)
            row += f"{'-' if v is None else f'{statistics.median(v):.1f} / {percentile(v, .95):.1f} / {max(v):.1f}':>28}"
        print(f"{operation:{width}}{row}")
    first = servers[0][0]
    for name, _ in servers[1:]:
        for question in answers[first].keys() & answers[name].keys():
            if answers[first][question] != answers[name][question]:
                print(f"the answers of {first} and {name} differ: {question}")
    if args.json:
        Path(args.json).write_text(json.dumps(numbers, indent=1))


if __name__ == "__main__":
    main()

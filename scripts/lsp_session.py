#!/usr/bin/env python3
"""A long session of an editor with a language server: does its memory level off, and are the answers right?

    python3 scripts/lsp_session.py --server NAME=PATH [--server NAME=PATH] --project DIR [--edits 1200] [--pause 0.03] [--seed 1]
        [--env NAME:VARIABLE=VALUE] [--logs DIR] [--limit SECONDS]

DIR is not written to; without --files and --second it is TypeScript 6. The session opens three files of one project, and types into them
in turn. For a third of the time, a file of the second project is open, too, and is closed again,
twice. After each edit it asks for a hover, and sometimes for a completion, for diagnostics, or for the references of a name. One edit
in eight comes while an earlier question is still being answered, which is cancelled. The session of a seed is always the same, so with two
servers the answers are compared (those that were not cancelled). Prints memory in ten parts of the session, and after idling.
"""
import argparse
import hashlib
import json
import os
import random
import re
import statistics
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from bench_lsp import CAPABILITIES, Memory, Server  # noqa: E402

WORD = "const benchValue = createSource(1).text;"


class Document:
    def __init__(self, root, name):
        """A file, and two names that it declares, for questions."""
        self.path = root / name
        self.uri = self.path.as_uri()
        self.text = self.path.read_text(encoding="utf-8")
        self.line = self.text.count("\n")
        self.typed = 0
        self.version = 0
        self.positions = []
        found = list(re.finditer(r"^(?:export )?(?:declare )?(?:abstract )?(?:function|class|interface|type|const) (\w+)", self.text, re.M))
        for declaration in (found[len(found) // 3], found[len(found) * 2 // 3]):
            before = self.text[:declaration.start(1)]
            self.positions.append({"line": before.count("\n"), "character": len(before) - before.rfind("\n") - 1})

    def open(self, server):
        self.version += 1
        self.typed = 0
        server.notify("textDocument/didOpen", {"textDocument": {"uri": self.uri, "languageId": "typescript", "version": self.version, "text": self.text}})

    def close(self, server):
        server.notify("textDocument/didClose", {"textDocument": {"uri": self.uri}})

    def edit(self, server):
        """The next letter at the end of the file; when the statement is complete, all of it is deleted."""
        self.version += 1
        start = end = self.typed
        new = ""
        if self.typed < len(WORD):
            new = WORD[self.typed]
            self.typed += 1
        else:
            start, self.typed = 0, 0
        server.notify("textDocument/didChange", {"textDocument": {"uri": self.uri, "version": self.version}, "contentChanges": [
            {"range": {"start": {"line": self.line, "character": start}, "end": {"line": self.line, "character": end}}, "text": new}]})


class Session:
    def __init__(self, server, limit):
        self.server = server
        self.limit = limit

    def send(self, method, params):
        self.server.next_id += 1
        self.server.send({"id": self.server.next_id, "method": method, **({} if params is None else {"params": params})})
        return self.server.next_id, method, time.perf_counter()

    def receive(self, *questions):
        """The answers, in any order: (message, milliseconds)."""
        answers = {}
        while len(answers) < len(questions):
            identity, message, now = self.server.answers.get(timeout=self.limit)
            if identity is None:
                raise SystemExit(f"the server has ended, code {self.server.process.wait(timeout=10)}")
            answers[identity] = message, now
        return [(answers[identity][0], (answers[identity][1] - sent) * 1000) for identity, _, sent in questions]


def run(name, exe, args, environment):
    log = open(Path(args.logs) / f"{name}.log", "wb") if args.logs else None
    root = Path(args.project).resolve()
    choose = random.Random(args.seed)
    server = Server(exe, root, environment, log)
    session = Session(server, args.limit)
    memory = Memory(server.process.pid)
    server.ask("initialize", {"processId": os.getpid(), "rootUri": root.as_uri(), "capabilities": CAPABILITIES,
                              "workspaceFolders": [{"uri": root.as_uri(), "name": root.name}]})
    server.notify("initialized", {})
    documents = [Document(root, name) for name in args.files]
    services = Document(root, args.second)
    for document in documents:
        document.open(server)
    times, answers, parts, cancelled = {}, [], [], 0

    def note(kind, answer):
        message, took = answer
        if "error" in message:
            raise SystemExit(f"{name}: {kind}: {message['error']}")
        times.setdefault(kind, []).append(took)
        result = message["result"]
        if kind == "completion" and result: # What can be imported is in the order in which threads have found it.
            result["items"].sort(key=lambda item: json.dumps(item, sort_keys=True))
        if kind == "references" and result:
            result = sorted(json.dumps(item, sort_keys=True) for item in result)
        text = json.dumps(result, sort_keys=True)
        if args.logs:
            (Path(args.logs) / f"{name}-{len(answers)}-{kind.split()[0]}.json").write_text(text)
        answers.append((kind, hashlib.sha256(text.encode()).hexdigest()))

    part = max(1, args.edits // 10)
    isOpen = False
    for edit in range(args.edits):
        # The second project is open from 20 to 40 % and from 60 to 75 % of the session.
        wanted = 0.2 <= edit / args.edits < 0.4 or 0.6 <= edit / args.edits < 0.75
        if wanted != isOpen:
            services.open(server) if wanted else services.close(server)
            isOpen = wanted
        # Some edits in one file, then some in another.
        if edit % 20 == 0 or (document is services and not isOpen):
            document = choose.choice([*documents, services] if isOpen else documents)
        what = {"textDocument": {"uri": document.uri}}
        position = {**what, "position": choose.choice(document.positions)}
        if args.collect and edit % args.collect == args.collect - 1:
            session.receive(session.send("custom/runGC", None))
        earlier = None
        if choose.random() < 1 / 8:
            method = choose.choice(["textDocument/references", "textDocument/diagnostic", "textDocument/completion"])
            params = {**what} if method.endswith("diagnostic") else {**position}
            if method.endswith("references"):
                params["context"] = {"includeDeclaration": True}
            earlier = session.send(method, params)
            time.sleep(choose.choice([0, 0.002, 0.01, 0.03]))
            server.notify("$/cancelRequest", {"id": earlier[0]})
            cancelled += 1
        document.edit(server)
        hover = session.send("textDocument/hover", position)
        if earlier:
            _, answer = session.receive(earlier, hover)
        else:
            answer, = session.receive(hover)
        note("hover", answer)
        kind = choose.random()
        if kind < 0.3 and document.typed:
            question = session.send("textDocument/completion", {**what, "position": {"line": document.line, "character": document.typed}})
            note("completion", session.receive(question)[0])
        elif kind < 0.6:
            note("diagnostics", session.receive(session.send("textDocument/diagnostic", what))[0])
        elif kind < 0.63:
            question = session.send("textDocument/references", {**position, "context": {"includeDeclaration": True}})
            note("references", session.receive(question)[0])
        time.sleep(args.pause)
        if edit % part == part - 1:
            parts.append(memory.phase())
    time.sleep(args.idle)
    idle = server.memory()
    note("hover after idling", session.receive(session.send("textDocument/hover", {"textDocument": {"uri": documents[0].uri}, "position": documents[0].positions[0]}))[0])
    if args.close:
        for document in documents:
            document.close(server)
        time.sleep(args.idle)
    closed = server.memory()
    server.close()
    print(f"\n{name}: {args.edits} edits, {cancelled} questions cancelled, exit code {server.process.returncode}")
    print("memory in each part, MB, average: " + "  ".join(f"{average:.0f}" for average, _ in parts))
    print("                         maximum: " + "  ".join(f"{peak:.0f}" for _, peak in parts))
    print(f"after {args.idle:g} s without a request: {idle:.0f} MB" + (f"; all files closed, and as long again: {closed:.0f} MB" if args.close else ""))
    for kind, values in times.items():
        values.sort()
        print(f"  {kind:20} n = {len(values):4}, median {statistics.median(values):.1f} ms, 95 % {values[int(len(values) * .95)]:.1f}, maximum {values[-1]:.1f}")
    return answers


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--server", action="append", required=True, metavar="NAME=PATH")
    parser.add_argument("--project", required=True)
    parser.add_argument("--files", nargs="+", default=["src/compiler/program.ts", "src/compiler/utilities.ts", "src/compiler/moduleNameResolver.ts"])
    parser.add_argument("--second", default="src/services/completions.ts", help="a file of another project")
    parser.add_argument("--edits", type=int, default=1200)
    parser.add_argument("--pause", type=float, default=0.03)
    parser.add_argument("--idle", type=float, default=33)
    parser.add_argument("--close", action="store_true", help="closes all files at the end, and looks at the memory once more")
    parser.add_argument("--collect", type=int, default=0, metavar="N", help="before every Nth edit, tells the server to give memory back, as it does after idling")
    parser.add_argument("--seed", type=int, default=1)
    parser.add_argument("--limit", type=float, default=300, help="seconds to wait for an answer")
    parser.add_argument("--env", action="append", default=[], metavar="NAME:VARIABLE=VALUE")
    parser.add_argument("--logs", help="a directory for what the servers write to stderr, and for all answers")
    args = parser.parse_args()
    results = []
    for server in args.server:
        name, exe = server.split("=", 1)
        environment = dict(e.split(":", 1)[1].split("=", 1) for e in args.env if e.split(":", 1)[0] == name)
        results.append((name, run(name, str(Path(exe).resolve()), args, environment)))
    first, expected = results[0]
    for name, answers in results[1:]:
        differ = [i for i, (a, b) in enumerate(zip(expected, answers)) if a != b]
        print(f"\nanswers of {first} and {name}: {len(expected)}, {len(differ)} differ" + (f", the first is number {differ[0]} ({expected[differ[0]][0]})" if differ else ""))
        if differ or len(expected) != len(answers):
            sys.exit(1)


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""
Edit the documentation from the built site, its languages side by side.

  docs-edit.py [--port PORT] [--bind ADDRESS]

Serves docs/_site the way docfx serve does, for local use only, with two
things added. Every block of an article (a heading, a paragraph, a list item,
a table, a listing, an alert) gets a pencil that opens the Markdown it was
built from; saving writes it back to its file under docs/ and the page comes
back rebuilt. And /_edit/ shows a page in English, French and Chinese side by
side: the three columns scroll together, each has its pencils and the reader
of the audio version, and a translation says whether it is in step with the
English page, shows what the English page changed since it was translated, and
is stamped from there once it is updated.

The server builds the site itself and keeps, on every block, the Markdown line
it comes from (DOCFX_KEEP_DEBUG_INFO, which the published site never sets). A
Markdown file that changes, saved from a page or from any editor, has the
articles of its language built again without the API reference, which is read
from the xrefmap.yml of the last full build: a second or two. Any other change
(a toc.yml, the template, an image) builds the whole language again. The
narrated pages are stamped with their audio after each build, and the blocks
an edit changed are synthesized when edge-tts is at hand (docs-audio.py).

The API reference comes from the metadata pass of make docs, which has to have
run once. docfx is the one on the PATH, or the command named by the DOCFX
environment variable. Nothing here is published.
"""
import argparse
import codecs
import difflib
import hashlib
import http.server
import importlib.util
import json
import mimetypes
import os
import queue
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import urllib.parse

SCRIPTS = os.path.dirname(os.path.abspath(__file__))
DOCS = os.path.normpath(os.path.join(SCRIPTS, "..", "..", "docs"))
SITE = os.path.join(DOCS, "_site")
# The pages of /_edit/ and what every page served gets added.
ASSETS = os.path.join(SCRIPTS, "docs-edit")
# The configuration of a build of the articles alone, written next to the
# docfx.json of its language for the time of the build: docfx only takes
# sources under the folder of its configuration.
PARTIAL = "docfx.edit.json"


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, os.path.join(SCRIPTS, file))
    assert spec is not None and spec.loader is not None, file
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


i18n = load("docs_i18n", "docs-i18n.py")
audio = load("docs_audio", "docs-audio.py")

# English is docs/ itself; a translation is a folder of docs/ holding a docfx.json.
LANGS = ["en"] + i18n.languages()

# Past this many blocks without audio on the pages a build changed, the audio
# is left to make docs-audio: synthesizing them would hold the next build for
# minutes.
SYNTHESIS_LIMIT = 40

# What every page served gets, at the end of its <head>: the language folders
# (to tell a link that leaves the page's language), the style and the script.
TAGS = (f'<meta name="docs-edit-langs" content="{",".join(LANGS)}">\n'
        '<link rel="stylesheet" href="/_edit/page.css">\n'
        '<script type="module" src="/_edit/page.js"></script>\n').encode()

# A line of docfx's output about a file: "<path>(<line>,<column>): warning <Code>: <message>".
WARNING = re.compile(r"^(?P<file>/[^:(]+?)(?:\((?P<line>\d+),\d+\))?: "
                     r"(?P<level>warning|info) (?P<code>\w+): (?P<message>.*)$")


def log(message):
    print(time.strftime("%H:%M:%S ") + message, flush=True)


def folder_of(lang):
    return DOCS if lang == "en" else os.path.join(DOCS, lang)


def site_of(lang):
    return SITE if lang == "en" else os.path.join(SITE, lang)


def sha1(data):
    return hashlib.sha1(data).hexdigest()


# ---------------------------------------------------------------------------
# What changed, and what it rebuilds

def scan():
    """The files of docs/ a build reads, with what tells a change: (modification time, size)."""
    found = {}
    for root, dirs, files in os.walk(DOCS):
        rel_root = os.path.relpath(root, DOCS)
        if rel_root == ".":
            dirs[:] = [d for d in dirs if d not in ("_site", "_audio", "obj", "bin") and not d.startswith(".")]
        else:
            dirs[:] = [d for d in dirs if not d.startswith(".")]
        if rel_root == "api":
            # The generated reference changes with a metadata pass only (make docs).
            files = [name for name in files if name in ("index.md", "toc.yml")]
            dirs[:] = []
        for name in files:
            if name == PARTIAL or name.startswith("."):
                continue
            path = os.path.join(root, name)
            try:
                st = os.stat(path)
            except OSError:
                continue
            found[os.path.relpath(path, DOCS).replace(os.sep, "/")] = (st.st_mtime_ns, st.st_size)
    return found


def languages_of(rel):
    """The languages whose build reads docs/<rel>."""
    parts = rel.split("/")
    if parts[0] in LANGS[1:]:
        return {parts[0]}
    if parts[0] == "templates":
        return {parts[1]} if len(parts) > 2 and parts[1] in LANGS[1:] else set(LANGS)
    # The API index and the images are part of every language's build.
    if parts[0] == "api" or "images" in parts:
        return set(LANGS)
    return {"en"}


# ---------------------------------------------------------------------------
# Building

class BuildFailed(Exception):
    pass


class Hub:
    """The browsers listening for builds, each on a queue of its own."""

    def __init__(self):
        self.lock = threading.Lock()
        self.clients = set()
        self.latest = {}

    def subscribe(self):
        q = queue.Queue()
        with self.lock:
            self.clients.add(q)
            latest = list(self.latest.values())
        return q, latest

    def unsubscribe(self, q):
        with self.lock:
            self.clients.discard(q)

    def send(self, event):
        with self.lock:
            if event["type"] in ("building", "built"):
                self.latest[event["lang"]] = event
            for q in self.clients:
                q.put(event)


class Builder:
    """Builds again, one language at a time, what the files that changed feed,
    then synthesizes the audio the new pages lack. The watcher thread asks, the
    build thread builds."""

    def __init__(self, docfx, hub):
        self.docfx = docfx
        self.hub = hub
        self.lock = threading.Condition()
        self.files = scan()
        # Language -> "pages" (its articles) or "full", with the files that asked.
        self.pending = {}
        self.reasons = {}
        # Language -> the files as they were when its last build started:
        # what the line numbers of its pages refer to.
        self.built_from = {}
        # Language -> why its last build failed, until one succeeds.
        self.failed = {}
        # Language -> built pages whose blocks may lack audio.
        self.voiceless = {}
        # Language -> the warnings its builds have reported so far: a build
        # reports the ones it adds, not the ones the pages already had.
        self.seen = {}
        self.told = set()

    def request(self, lang, kind, reason):
        with self.lock:
            if self.pending.get(lang) != "full":
                self.pending[lang] = kind
            self.reasons.setdefault(lang, set()).add(reason)
            self.lock.notify()

    def stale(self, lang, rel):
        """Why the pages of lang were not built from the file as it is now, or
        None when they were."""
        try:
            st = os.stat(os.path.join(DOCS, rel))
        except OSError:
            return f"docs/{rel} is gone"
        with self.lock:
            if self.built_from.get(lang, {}).get(rel) == (st.st_mtime_ns, st.st_size):
                return None
            if lang in self.failed:
                # No build is coming: waiting would not help.
                return (f"docs/{rel} changed since this page was built, and the last build of the "
                        f"{lang} pages failed: {self.failed[lang]}")
        return f"docs/{rel} changed since this page was built: wait for the page to come back"

    def watch(self):
        while True:
            time.sleep(0.3)
            now = scan()
            with self.lock:
                changed = sorted(rel for rel in now.keys() | self.files.keys() if now.get(rel) != self.files.get(rel))
                self.files = now
            for rel in changed:
                for lang in languages_of(rel):
                    self.request(lang, "pages" if rel.endswith(".md") else "full", rel)

    def run(self):
        while True:
            with self.lock:
                while not self.pending and not self.voiceless:
                    self.lock.wait()
                building = bool(self.pending)
            if building:
                # An editor can write a file in two goes: wait until the
                # requests stop for a moment.
                while True:
                    with self.lock:
                        before = (dict(self.pending), {k: len(v) for k, v in self.reasons.items()})
                    time.sleep(0.25)
                    with self.lock:
                        if before == (self.pending, {k: len(v) for k, v in self.reasons.items()}):
                            taken, reasons = self.pending, self.reasons
                            self.pending, self.reasons = {}, {}
                            snapshot = dict(self.files)
                            break
                for lang in LANGS:
                    if lang in taken:
                        self.build(lang, taken[lang], sorted(reasons.get(lang, ())), snapshot)
                continue
            # Builds first: the audio of the pages built waits for a quiet moment.
            with self.lock:
                lang = next(iter(self.voiceless))
                pages = self.voiceless.pop(lang)
            self.synthesize(lang, pages)

    def build(self, lang, kind, reasons, snapshot):
        if kind == "pages" and not os.path.isfile(os.path.join(site_of(lang), "xrefmap.yml")):
            kind = "full"
        self.hub.send({"type": "building", "lang": lang, "kind": kind, "files": reasons[:8]})
        started = time.monotonic()
        try:
            if kind == "full":
                output = self.docfx_build(lang, "docfx.json")
                changed = ["*"]
            else:
                with tempfile.TemporaryDirectory(prefix="docs-edit-") as out:
                    config = os.path.join(folder_of(lang), PARTIAL)
                    with open(config, "w", encoding="utf-8") as f:
                        json.dump(partial_config(lang, out), f, indent=2)
                    try:
                        output = self.docfx_build(lang, PARTIAL)
                    finally:
                        os.remove(config)
                    changed = publish(lang, out)
            self.stamp_audio(lang)
        except BuildFailed as e:
            log(f"{lang}: build failed: {e}")
            with self.lock:
                self.failed[lang] = str(e)
            self.hub.send({"type": "built", "lang": lang, "ok": False, "kind": kind, "error": str(e),
                           "files": reasons[:8]})
            return
        with self.lock:
            self.built_from[lang] = snapshot
            self.failed.pop(lang, None)
        seconds = round(time.monotonic() - started, 1)
        found = build_warnings(output)
        keys = {(w["file"], w["code"], w["message"]) for w in found}
        if lang not in self.seen:
            warnings = [w for w in found if w["level"] == "warning"]
            self.seen[lang] = keys
        else:
            warnings = [w for w in found if (w["file"], w["code"], w["message"]) not in self.seen[lang]]
            self.seen[lang] |= keys
        shown = "every page" if changed == ["*"] else f"{len(changed)} page(s) changed"
        log(f"{lang}: built in {seconds} s ({kind}), {shown}"
            + "".join(f"\n    {w['level']} {w['code']} {w['file']}:{w['line'] or ''} {w['message']}" for w in warnings))
        self.hub.send({"type": "built", "lang": lang, "ok": True, "kind": kind, "seconds": seconds,
                       "changed": changed, "warnings": warnings[:30], "files": reasons[:8]})
        if lang in audio.NARRATED:
            folders = audio.NARRATED[lang]["pages"]
            narrated = [p for p in changed if p == "*" or any(p.startswith(f + "/") for f in folders)]
            if narrated:
                with self.lock:
                    self.voiceless.setdefault(lang, set()).update(narrated)
                    self.lock.notify()

    def docfx_build(self, lang, config):
        env = dict(os.environ, DOCFX_KEEP_DEBUG_INFO="true")
        try:
            run = subprocess.run(self.docfx + ["build", config], cwd=folder_of(lang), env=env,
                                 capture_output=True, text=True, timeout=900)
        except FileNotFoundError as e:
            raise BuildFailed(f"docfx is not at {self.docfx[0]} any more: name it in DOCFX "
                              "and start docs-edit.py again") from e
        except (OSError, subprocess.TimeoutExpired) as e:
            raise BuildFailed(str(e)) from e
        if run.returncode != 0:
            lines = [line for line in (run.stdout + run.stderr).splitlines() if "error" in line.lower()]
            raise BuildFailed("\n".join(lines[-6:]) or f"docfx exited with {run.returncode}")
        return run.stdout

    def stamp_audio(self, lang):
        if lang not in audio.NARRATED:
            return
        run = subprocess.run([sys.executable, "-I", os.path.join(SCRIPTS, "docs-audio.py"), "build",
                              "--lang", lang, "--no-synthesis"], capture_output=True, text=True)
        if run.returncode != 0:
            log(f"{lang}: docs-audio.py could not stamp the pages: {(run.stderr or run.stdout).strip()}")

    def synthesize(self, lang, pages):
        voice = audio.NARRATED[lang]["voice"]
        store = os.path.join(audio.STORE, lang)
        site = site_of(lang)
        paths = audio.narrated_pages(lang) if "*" in pages else [os.path.join(site, p) for p in sorted(pages)]
        wanted, where = {}, set()
        for path in paths:
            try:
                blocks = audio.Page(audio.STAMP.sub("", audio.read(path)), lang).blocks
            except audio.Unreadable:
                continue
            for block in blocks:
                name = audio.audio_name(block.text, voice)
                if not os.path.isfile(os.path.join(store, name + ".mp3")):
                    wanted[name] = block.text
                    where.add(os.path.relpath(path, site).replace(os.sep, "/"))
        if not wanted:
            return
        if len(wanted) > SYNTHESIS_LIMIT:
            self.notice(f"{lang}: {len(wanted)} blocks have no audio; make docs-audio synthesizes them", once=lang)
            return
        log(f"{lang}: synthesizing {len(wanted)} block(s) with {voice}")
        try:
            failures = audio.synthesize(wanted, voice, store)
        except audio.Unreadable as e:
            self.notice(f"{lang}: the edited blocks have no audio: {e}", once="edge-tts")
            return
        self.stamp_audio(lang)
        done = len(wanted) - len(failures)
        log(f"{lang}: {done} block(s) synthesized" + (f", {len(failures)} failed" if failures else ""))
        self.hub.send({"type": "audio", "lang": lang, "pages": sorted(where), "synthesized": done,
                       "failed": len(failures)})

    def notice(self, message, once=None):
        if once is not None:
            if once in self.told:
                return
            self.told.add(once)
        log(message)
        self.hub.send({"type": "notice", "message": message})


def partial_config(lang, out):
    """The docfx.json of lang building its articles alone: the API reference is
    left out and its links resolved through the xrefmap.yml of the full build."""
    with open(os.path.join(folder_of(lang), "docfx.json"), encoding="utf-8") as f:
        config = json.load(f)
    config.pop("metadata", None)
    build = config["build"]
    for entry in build["content"]:
        # The tables of contents are YAML too, and every page lists its own.
        entry["files"] = [re.sub(r"\*\.yml$", "toc.yml", pattern) for pattern in entry["files"]]
    build["output"] = out
    build["xref"] = list(build.get("xref", [])) + [os.path.join(site_of(lang), "xrefmap.yml")]
    return config


def publish(lang, out):
    """Copy into the site the pages of a build of the articles that differ from
    the ones it holds. The tables of contents are left: without the API reference
    in the build, their API entries lose their links."""
    site = site_of(lang)
    changed = []
    for root, _, files in os.walk(out):
        for name in files:
            if not name.endswith(".html") or name == "toc.html":
                continue
            source = os.path.join(root, name)
            rel = os.path.relpath(source, out)
            target = os.path.join(site, rel)
            with open(source, encoding="utf-8", newline="") as f:
                new = f.read()
            try:
                with open(target, encoding="utf-8", newline="") as f:
                    if audio.STAMP.sub("", f.read()) == new:
                        continue
            except OSError:
                pass
            os.makedirs(os.path.dirname(target), exist_ok=True)
            with open(target + ".part", "w", encoding="utf-8", newline="") as f:
                f.write(new)
            os.replace(target + ".part", target)
            changed.append(rel.replace(os.sep, "/"))
    return sorted(changed)


def build_warnings(output):
    """The warnings of a build, and its information about broken links: a
    translation reports its broken links at that level."""
    found = []
    for line in output.splitlines():
        m = WARNING.match(line.strip())
        if not m or (m["level"] == "info" and not m["code"].startswith("Invalid")):
            continue
        found.append({"level": m["level"], "code": m["code"], "line": int(m["line"]) if m["line"] else None,
                      "file": os.path.relpath(m["file"], DOCS).replace(os.sep, "/"), "message": m["message"]})
    return found


# ---------------------------------------------------------------------------
# The Markdown of a block

BLANK = re.compile(r"^\s*$")
# What a block's lines do not take from the lines before the next block: blank
# lines, the anchor docs-i18n.py puts in front of a translated heading, a
# comment (a screenshot note is about what follows it), and the lines that open
# and close a row and its columns (:::row:::, :::column-end:::), which belong
# to the layout of the page and not to the block next to them.
TRAILING = re.compile(r'^\s*(?:<a id="[^"]*"></a>|<!--.*-->|:::(?:row|column)(?:-end)?(?:\s[^:]*)?:::)?\s*$')
FENCE = re.compile(r"^ {0,3}(`{3,}|~{3,})")
SETEXT = re.compile(r"^ {0,3}(?:=+|-+)\s*$")


class Refused(Exception):
    def __init__(self, status, message):
        super().__init__(message)
        self.status = status


def extent(lines, start, kind, following):
    """The first and last lines (from 1) of the Markdown of the block docfx built
    from line start, given its kind and the line the next block starts at (0 for
    none). A paragraph, a table and an alert end at a blank line, a listing at its
    closing fence, a list item where the next block starts."""
    count = len(lines) - (1 if lines and lines[-1] == "" else 0)
    if not 1 <= start <= count:
        raise Refused(409, f"line {start} is past the end of the file: rebuild the page")

    def at(n):
        return lines[n - 1].rstrip("\r")

    limit = min(following - 1 if following and following > start else count, count)
    if kind == "heading":
        end = start
        if not at(start).lstrip().startswith("#") and start < limit and SETEXT.match(at(start + 1)):
            end = start + 1
    elif kind == "rule":
        end = start
    elif kind == "code" and (fence := FENCE.match(at(start))):
        mark = fence.group(1)
        closing = re.compile(rf"^ {{0,3}}{re.escape(mark[0])}{{{len(mark)},}}\s*$")
        end = start + 1
        while end < count and not closing.match(at(end)):
            end += 1
    elif kind in ("paragraph", "table", "quote"):
        end = start
        while end < limit and not BLANK.match(at(end + 1)):
            end += 1
    else:
        end = limit
    while end > start and TRAILING.match(at(end)):
        end -= 1
    return start, end


def between(lines, previous, previous_kind, following):
    """The lines of a block docfx gave no line to (raw HTML, the diagrams): from
    the end of the block before it, or of the front matter, to the start of the
    block after it."""
    count = len(lines) - (1 if lines and lines[-1] == "" else 0)
    if previous:
        start = extent(lines, previous, previous_kind, following)[1] + 1
    else:
        start = body_start(lines)
    limit = min(following - 1 if following and following > start else count, count)
    while start <= limit and TRAILING.match(lines[start - 1].rstrip("\r")):
        start += 1
    if start > limit:
        raise Refused(409, "this block is written inside the one above it: edit that one")
    return extent(lines, start, "html", following)


def source_path(lang, file):
    """The Markdown file a page of lang names in sourcefile, refused unless it is
    one of that language's pages."""
    if lang not in LANGS or not isinstance(file, str) or not file.endswith(".md"):
        raise Refused(400, "not a Markdown page")
    root = folder_of(lang)
    path = os.path.normpath(os.path.join(root, file))
    if not path.startswith(root + os.sep) or path.startswith(SITE + os.sep):
        raise Refused(400, "not a page of docs/")
    if lang == "en" and any(path.startswith(folder_of(other) + os.sep) for other in LANGS[1:]):
        raise Refused(400, "not an English page")
    if not os.path.isfile(path):
        raise Refused(404, f"no file docs/{os.path.relpath(path, DOCS)}")
    return path


def read_lines(path):
    with open(path, "rb") as f:
        data = f.read()
    bom = data.startswith(codecs.BOM_UTF8)
    try:
        text = data[3 if bom else 0:].decode("utf-8")
    except UnicodeDecodeError as e:
        raise Refused(409, f"not UTF-8: {e}") from e
    return data, bom, text.split("\n")


def body_start(lines):
    """The first line (from 1) after the front matter, which is no block: on a
    translation it holds the source_hash that docs-i18n.py stamp writes."""
    _, body = i18n.split_front_matter("\n".join(line.rstrip("\r") for line in lines))
    return len(lines) - len(body.split("\n")) + 1


def get_block(builder, lang, file, line, kind, following, previous=0, previous_kind=""):
    path = source_path(lang, file)
    rel = os.path.relpath(path, DOCS).replace(os.sep, "/")
    why = builder.stale(lang, rel)
    if why:
        raise Refused(409, why)
    data, _, lines = read_lines(path)
    if line and line < body_start(lines):
        raise Refused(400, "the front matter is not a block")
    if line:
        start, end = extent(lines, line, kind, following)
    else:
        start, end = between(lines, previous, previous_kind, following)
    return {"file": f"docs/{rel}", "start": start, "end": end, "token": sha1(data),
            "text": "\n".join(line.rstrip("\r") for line in lines[start - 1:end])}


def put_block(lang, file, start, end, token, text):
    path = source_path(lang, file)
    data, bom, lines = read_lines(path)
    if sha1(data) != token:
        raise Refused(409, "the file changed since the editor opened: copy your text, then reload the page")
    count = len(lines) - (1 if lines and lines[-1] == "" else 0)
    if not (isinstance(start, int) and isinstance(end, int) and body_start(lines) <= start <= end <= count):
        raise Refused(400, "lines out of range, or in the front matter")
    crlf = lines[start - 1].endswith("\r")
    new = text.replace("\r\n", "\n").replace("\r", "\n").strip("\n")
    if [line.rstrip("\r") for line in lines[start - 1:end]] == (new.split("\n") if new.strip() else []):
        return {"unchanged": True, "start": start, "end": end}
    replacement = [line + ("\r" if crlf else "") for line in new.split("\n")] if new.strip() else []
    lines[start - 1:end] = replacement
    # A block taken out leaves the blank lines around it in a row: one is enough.
    if not replacement and 1 < start <= len(lines) and BLANK.match(lines[start - 2]) and BLANK.match(lines[start - 1]) \
            and start - 1 < len(lines) - 1:
        del lines[start - 1]
    out = ("\n".join(lines)).encode("utf-8")
    # Written in place, so that the file keeps its links and its permissions.
    with open(path, "wb") as f:
        f.write((codecs.BOM_UTF8 if bom else b"") + out)
    log(f"{lang}: docs/{os.path.relpath(path, DOCS)} lines {start}-{end} rewritten")
    return {"unchanged": False, "start": start, "end": start + len(replacement) - 1}


# ---------------------------------------------------------------------------
# The state of a translation

WORDS = re.compile(r"\s+|\w+|[^\w\s]")


def marked(old, new):
    """Two versions of a line, each cut into (text, changed) parts: a sentence
    added at the end of a long paragraph is found at a glance."""
    a, b = WORDS.findall(old), WORDS.findall(new)
    left, right = [], []
    for op, i1, i2, j1, j2 in difflib.SequenceMatcher(None, a, b, autojunk=False).get_opcodes():
        left.append(["".join(a[i1:i2]), op != "equal"])
        right.append(["".join(b[j1:j2]), op != "equal"])
    return [p for p in left if p[0]], [p for p in right if p[0]]


def english_diff(sha, english_text):
    """What the English page changed since the version a translation was stamped
    from, as lines of the unified diff, each a kind and its parts."""
    run = subprocess.run(["git", "cat-file", "-p", sha], cwd=DOCS, capture_output=True)
    if run.returncode != 0:
        return None
    old = run.stdout.decode("utf-8", "replace").replace("\r\n", "\n")
    lines = list(difflib.unified_diff(old.split("\n"), english_text.split("\n"), lineterm="", n=2))[2:800]
    out = []
    i = 0
    while i < len(lines):
        if lines[i].startswith("-"):
            # A run of removed lines and the run of added lines after it: paired
            # one for one, they are the same lines rewritten.
            j = i
            while j < len(lines) and lines[j].startswith("-"):
                j += 1
            k = j
            while k < len(lines) and lines[k].startswith("+"):
                k += 1
            removed, added = lines[i:j], lines[j:k]
            if len(removed) == len(added):
                pairs = [marked(r[1:], a[1:]) for r, a in zip(removed, added)]
                out += [{"kind": "del", "parts": left} for left, _ in pairs]
                out += [{"kind": "add", "parts": right} for _, right in pairs]
            else:
                out += [{"kind": "del", "parts": [[r[1:], False]]} for r in removed]
                out += [{"kind": "add", "parts": [[a[1:], False]]} for a in added]
            i = k
            continue
        line = lines[i]
        kind = "hunk" if line.startswith("@@") else "add" if line.startswith("+") else "same"
        out.append({"kind": kind, "parts": [[line if kind == "hunk" else line[1:], False]]})
        i += 1
    return out


def status(page):
    rel = page[:-5] + ".md" if page.endswith(".html") else None
    if rel is None or ".." in rel.split("/") or not os.path.isfile(os.path.join(DOCS, rel)):
        return {"page": page, "source": None, "langs": {}}
    english = os.path.join(DOCS, rel)
    english_text = i18n.read(english)
    current = i18n.git_hash(english)
    langs = {"en": {"state": "reference", "file": f"docs/{rel}"}}
    for lang in LANGS[1:]:
        path = os.path.join(DOCS, lang, rel)
        if not os.path.isfile(path):
            langs[lang] = {"state": "missing", "file": f"docs/{lang}/{rel}"}
            continue
        text = i18n.read(path)
        sha = i18n.stored_hash(rel, text)
        state = "unstamped" if sha is None else "ok" if sha == current else "stale"
        problems = [{"message": message, "line": line} for message, line in i18n.compare(rel, english_text, text, lang)]
        langs[lang] = {"state": state, "file": f"docs/{lang}/{rel}", "problems": problems,
                       "diff": english_diff(sha, english_text) if state == "stale" else None}
    return {"page": page, "source": f"docs/{rel}", "langs": langs}


def stamp(lang, page):
    if lang not in LANGS[1:] or not page.endswith(".html"):
        raise Refused(400, "only a translated page is stamped")
    path = source_path(lang, page[:-5] + ".md")
    run = subprocess.run([sys.executable, "-I", os.path.join(SCRIPTS, "docs-i18n.py"), "stamp", path],
                         capture_output=True, text=True)
    if run.returncode != 0:
        raise Refused(409, (run.stderr or run.stdout).strip())
    log(run.stdout.strip())
    return {"stamped": f"docs/{os.path.relpath(path, DOCS)}"}


# ---------------------------------------------------------------------------
# Serving

TYPES = {".js": "text/javascript", ".mjs": "text/javascript", ".json": "application/json", ".svg": "image/svg+xml",
         ".woff2": "font/woff2", ".woff": "font/woff", ".mp3": "audio/mpeg", ".yml": "text/yaml; charset=utf-8",
         ".html": "text/html; charset=utf-8", ".css": "text/css; charset=utf-8", ".ico": "image/x-icon"}


class Handler(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "docs-edit"
    server: "Server"

    def log_message(self, format, *args):
        pass

    def do_GET(self):
        self.route(head=False)

    def do_HEAD(self):
        self.route(head=True)

    def do_POST(self):
        url = urllib.parse.urlsplit(self.path)
        try:
            self.check_origin()
            # Asked from a page of this server: a form of another site cannot
            # set this header without the server allowing it first.
            if self.headers.get("X-Docs-Edit") != "1":
                raise Refused(403, "missing X-Docs-Edit header")
            length = int(self.headers.get("Content-Length") or 0)
            body = json.loads(self.rfile.read(length) or b"{}")
            if url.path == "/_edit/api/block":
                result = put_block(body.get("lang"), body.get("file"), body.get("start"), body.get("end"),
                                   body.get("token"), body.get("text") or "")
            elif url.path == "/_edit/api/stamp":
                result = stamp(body.get("lang"), body.get("page") or "")
            else:
                raise Refused(404, "no such call")
            self.send_json(200, result)
        except Refused as e:
            self.send_json(e.status, {"error": str(e)})
        except (ValueError, TypeError) as e:
            self.send_json(400, {"error": f"bad request: {e}"})

    def check_origin(self):
        # A page of another site that resolves its own name to this machine
        # (DNS rebinding) still sends its own name as the host.
        host = (self.headers.get("Host") or "").rsplit(":", 1)[0]
        if host not in ("localhost", "127.0.0.1", "[::1]"):
            raise Refused(403, "served to localhost only")

    def route(self, head):
        url = urllib.parse.urlsplit(self.path)
        path = urllib.parse.unquote(url.path)
        try:
            if path.startswith("/_edit/api/"):
                self.check_origin()
                q = {k: v[-1] for k, v in urllib.parse.parse_qs(url.query).items()}
                if path == "/_edit/api/events":
                    self.events()
                elif path == "/_edit/api/block":
                    self.send_json(200, get_block(self.server.builder, q.get("lang"), q.get("file"),
                                                  int(q.get("line", 0)), q.get("kind", ""), int(q.get("next", 0)),
                                                  int(q.get("prev", 0)), q.get("prevkind", "")))
                elif path == "/_edit/api/status":
                    self.send_json(200, status(q.get("page", "")))
                else:
                    raise Refused(404, "no such call")
            elif path.startswith("/_edit/"):
                name = path[len("/_edit/"):] or "index.html"
                self.send_file(os.path.join(ASSETS, name), ASSETS, head)
            else:
                self.send_file(os.path.join(SITE, path.lstrip("/")), SITE, head, inject=True)
        except Refused as e:
            self.send_json(e.status, {"error": str(e)})
        except ValueError as e:
            self.send_json(400, {"error": f"bad request: {e}"})

    def send_json(self, code, value):
        data = json.dumps(value).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(data)

    def send_file(self, path, root, head, inject=False):
        path = os.path.normpath(path)
        if path != root and not path.startswith(root + os.sep):
            raise Refused(404, "not found")
        if os.path.isdir(path):
            if not self.path.split("?")[0].endswith("/"):
                self.send_response(301)
                self.send_header("Location", self.path.split("?")[0] + "/")
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            path = os.path.join(path, "index.html")
        if not os.path.isfile(path):
            data = b"<!DOCTYPE html><title>Not found</title><p>No page here.</p>"
            self.send_response(404)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            if not head:
                self.wfile.write(data)
            return
        with open(path, "rb") as f:
            data = f.read()
        kind = (TYPES.get(os.path.splitext(path)[1].lower()) or mimetypes.guess_type(path)[0]
                or "application/octet-stream")
        if inject and path.endswith(".html"):
            data = data.replace(b"</head>", TAGS + b"</head>", 1)
        code, first, last = 200, 0, len(data) - 1
        # The browser asks for audio by ranges, to seek in it.
        m = re.match(r"bytes=(\d*)-(\d*)$", self.headers.get("Range") or "")
        if m and data and not path.endswith(".html") and (m[1] or m[2]):
            if m[1]:
                first, last = int(m[1]), min(int(m[2]) if m[2] else len(data) - 1, len(data) - 1)
            else:
                first = max(len(data) - int(m[2]), 0)
            if first > last:
                self.send_response(416)
                self.send_header("Content-Range", f"bytes */{len(data)}")
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            code = 206
        body = data[first:last + 1]
        self.send_response(code)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Accept-Ranges", "bytes")
        if code == 206:
            self.send_header("Content-Range", f"bytes {first}-{last}/{len(data)}")
        # Every page can change under the browser at the next build.
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        if not head:
            self.wfile.write(body)

    def events(self):
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.close_connection = True
        q, latest = self.server.hub.subscribe()
        try:
            self.wfile.write(self.event({"type": "hello", "langs": LANGS, "latest": latest}))
            self.wfile.flush()
            while True:
                try:
                    event = q.get(timeout=15)
                except queue.Empty:
                    self.wfile.write(b": still here\n\n")
                else:
                    self.wfile.write(self.event(event))
                self.wfile.flush()
        except (BrokenPipeError, ConnectionResetError, OSError):
            pass
        finally:
            self.server.hub.unsubscribe(q)

    @staticmethod
    def event(value):
        return f"data: {json.dumps(value)}\n\n".encode()


class Server(http.server.ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True

    def __init__(self, address, hub, builder):
        super().__init__(address, Handler)
        self.hub = hub
        self.builder = builder


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--port", type=int, default=8080)
    parser.add_argument("--bind", default="127.0.0.1", help="the address to listen on (default: 127.0.0.1)")
    args = parser.parse_args()

    docfx = shlex.split(os.environ.get("DOCFX", "docfx"))
    if shutil.which(docfx[0]) is None:
        raise SystemExit(f"{docfx[0]} is not on the PATH: install docfx (make docs does) or name it in DOCFX")
    api = os.path.join(DOCS, "api")
    if not os.path.isdir(api) or not any(n.endswith(".yml") and n != "toc.yml" for n in os.listdir(api)):
        log("docs/api holds no API reference: run make docs once, or the links to it stay broken")

    hub = Hub()
    builder = Builder(docfx, hub)
    # The port first: a server that cannot listen has nothing to build for.
    try:
        server = Server((args.bind, args.port), hub, builder)
    except OSError as e:
        raise SystemExit(f"cannot listen on {args.bind}:{args.port}: {e.strerror} (pick another with --port)") from e
    for lang in LANGS:
        builder.request(lang, "pages", "start")
    threading.Thread(target=builder.run, daemon=True).start()
    threading.Thread(target=builder.watch, daemon=True).start()
    log(f"Editing the docs on http://localhost:{args.port}/_edit/ (Ctrl+C to stop)")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        for lang in LANGS:
            config = os.path.join(folder_of(lang), PARTIAL)
            if os.path.exists(config):
                os.remove(config)
    return 0


if __name__ == "__main__":
    sys.exit(main())

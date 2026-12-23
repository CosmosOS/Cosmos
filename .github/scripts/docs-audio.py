#!/usr/bin/env python3
"""
Give the built documentation an audio version, read block by block.

  build [--lang LANG] [--no-synthesis] [--strict]
        find the blocks of the narrated pages of docs/_site that are read
        aloud, synthesize the ones the store does not hold yet, and stamp each
        block that has audio with the name of its file
  text PAGE...
        print what is read aloud for a built page, one block per line (for
        debugging the pronunciation)

The pages that get audio are listed per language in NARRATED. A block is a
heading, a paragraph, a list item or an alert of the page's <article>. Code
listings, tables and images are not read. What is said for a block is its
text, with the identifiers of its inline code split into words.

An audio file is named after a hash of what it says and of the voice that says
it. A block whose text changes therefore gets a new file, and a file is never
played against a text it does not read. The files are kept in a store outside
the site (docs/_audio, not versioned, or the folder given with --store) and
copied to docs/_site/audio/<lang>/. CI gives as its store the audio/ folder
already published on the Pages site, so that a deploy synthesizes only the
blocks that changed (.github/workflows/build-docs.yml).
A block the store has no audio for is left unstamped and reported. The player
of the site (docs/templates/custom/public/reader.js) offers the blocks that
carry a data-audio attribute and nothing else, so a page without any stays as
it was.

Synthesis runs the edge-tts command (https://github.com/rany2/edge-tts), found
on the PATH or named by the EDGE_TTS environment variable.
"""
import argparse
import concurrent.futures
import hashlib
import os
import re
import shlex
import shutil
import subprocess
import sys
import threading
import time
from html.parser import HTMLParser

DOCS = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "docs"))
SITE = os.path.join(DOCS, "_site")
STORE = os.path.join(DOCS, "_audio")

# What is read aloud, by language: the voice that reads it, and the folders of
# that language's site whose pages are narrated.
NARRATED = {
    "en": {"voice": "en-US-AvaNeural", "pages": ["articles/user"]},
    "fr": {"voice": "fr-FR-DeniseNeural", "pages": ["articles/user"]},
}

HEADINGS = {"h1", "h2", "h3", "h4", "h5", "h6"}
# An item is a block of its own, not its whole list: the items of the guide
# run to a paragraph each, and a reader steps and resumes block by block.
ITEMS = {"li", "dt", "dd"}
# The classes docfx gives the <div> of an alert (> [!NOTE] and the like).
ALERTS = {"NOTE", "TIP", "IMPORTANT", "WARNING", "CAUTION"}
# Elements whose content is never read, wherever they sit: a listing or a
# table read cell by cell is noise to a listener.
SILENT = {"pre", "table", "figure", "svg", "math", "script", "style", "nav", "iframe", "video", "audio",
          "template", "button"}
# Elements that end a sentence when they close inside a block: the title of
# an alert and the items of a nested list seldom carry their own full stop.
BREAKS = HEADINGS | ITEMS | {"p", "div"}
VOID = {"area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"}

BREAK = "\x00"
CODE_END = "\x01"
STAMP = re.compile(r' data-audio="[0-9a-f]+"')
# Synthesis stops after this many blocks failed in a row.
GIVE_UP = 10

# Units and numbers a voice reads badly as written: it says the abbreviation
# of a binary size as a word, and that of a bit rate differently from one
# sentence to the next. A size is singular when it counts one and, in English,
# when a determiner opens it, since it then qualifies the noun that follows (a
# 4 KiB boundary, every 2 MiB block). A B counts bytes only after a space: the
# B of "SP 800-90B" names a document. A long hexadecimal number is announced,
# not spelled out digit by digit.
UNITS = {
    "en": [(r"\bKiB\b", "kibibytes"), (r"\bMiB\b", "mebibytes"), (r"\bGiB\b", "gibibytes"),
           (r"(?<![\d.,])1 (kibi|mebi|gibi)bytes\b", r"1 \1byte"),
           (r"(?i)\b(a|an|the|each|every|per|two|three|four|five|six|seven|eight|nine|ten) "
            r"(\d+) (kibi|mebi|gibi)bytes\b", r"\1 \2 \3byte"),
           (r"\bMb/s\b", "megabits per second"),
           (r"(\d) B\b", r"\1 bytes"),
           (r"\b0x[0-9A-Fa-f]{6,}\b", "(a hex value)"),
           (r"\b0x([0-9A-Fa-f]{1,5})\b", r"hex \1")],
    "fr": [(r"\bKi[oB]\b", "kibioctets"), (r"\bMi[oB]\b", "mébioctets"), (r"\bGi[oB]\b", "gibioctets"),
           (r"(?<![\d.,])1 (kibi|mébi|gibi)octets\b", r"1 \1octet"),
           (r"\bMb/s\b", "mégabits par seconde"),
           (r"(\d) B\b", r"\1 octets"),
           (r"\b0x[0-9A-Fa-f]{6,}\b", "(valeur hexadécimale)"),
           (r"\b0x([0-9A-Fa-f]{1,5})\b", r"hexa \1")],
}

# What a voice gets wrong in the running text, where the units and the
# slashes of the code spans are words already. The English voice says the
# slash that joins two words (PS/2, X/Y, try / catch), which the French one
# passes over; the French one reads E/S as a word of its own. Both read a
# fraction (1/8) right.
PROSE = {
    "en": [(r"(?<=[A-Za-z]) / (?=\w)", ", "), (r"(?<=[A-Za-z])/(?=\w)", " ")],
    "fr": [(r"\bE/S\b", "entrées-sorties")],
}

# How the operators of an inline code span are said, the longer ones first. A
# dash between spaces is left to the voice: in the guide it separates the two
# halves of a log line more often than it subtracts.
OPERATORS = {
    "en": [("=>", " goes to "), ("<=", " less than or equal to "), (">=", " greater than or equal to "),
           ("==", " equals "), ("->", " arrow "), ("=", " equals "),
           ("+", " plus "), ("|", " "), ("*", " "), ("/", " slash "),
           ("<", " "), (">", " ")],
    "fr": [("=>", " conduit à "), ("<=", " inférieur ou égal à "), (">=", " supérieur ou égal à "),
           ("==", " égale "), ("->", " flèche "), ("=", " égale "),
           ("+", " plus "), ("|", " "), ("*", " "), ("/", " slash "),
           ("<", " "), (">", " ")],
}


class Unreadable(Exception):
    pass


def read(path):
    # newline="": the page is written back with one attribute per block added
    # and not a byte more, so its line endings are kept as docfx wrote them.
    try:
        with open(path, encoding="utf-8", newline="") as f:
            return f.read()
    except (OSError, UnicodeDecodeError) as e:
        raise Unreadable(f"cannot read {os.path.relpath(path, DOCS)}: {e}") from e


def write(path, text):
    # Through a temporary file: a run stopped while it stamps (a CI step that
    # times out) leaves each page whole, stamped or not.
    with open(path + ".part", "w", encoding="utf-8", newline="") as f:
        f.write(text)
    os.replace(path + ".part", path)


def spoken_units(text, lang):
    for pattern, said in UNITS[lang]:
        text = re.sub(pattern, said, text)
    return text


def spoken_code(code, lang):
    """How an inline code span is said: its operators as words, and each
    identifier split where its case changes (TryStartPlayback is read as three
    words, not spelled out)."""
    said = spoken_units(code, lang).replace("_", " ").replace("`", "")
    for operator, word in OPERATORS[lang]:
        said = said.replace(operator, word)
    said = re.sub(r"([a-z0-9])([A-Z])", r"\1 \2", said)
    said = re.sub(r"([A-Z]+)([A-Z][a-z])", r"\1 \2", said)
    return said.replace("()", "")


def spoken(parts, kind, lang):
    """What the voice is given for a block, from the pieces of text collected in it."""
    text = "".join(parts)
    # A plural or a possessive written against an inline code span (the
    # `using`s, `TimerManager`'s) stays attached to it.
    text = re.sub(rf"{CODE_END}(?=s(?![A-Za-z0-9])|['’]s\b)", "", text).replace(CODE_END, " ")
    text = re.sub(rf"(?:\s*{BREAK})+", BREAK, text)
    text = re.sub(rf"^\s*{BREAK}", "", text)
    text = re.sub(rf"([.!?:;,…])\s*{BREAK}", r"\1 ", text)
    text = text.replace(BREAK, ". ")
    # A name written outside a code span is said as one inside it, its
    # underscores as spaces: a voice says "underscore" (FEATURES_OK).
    text = re.sub(r"(?<=\w)_(?=\w)", " ", text)
    text = " ".join(spoken_units(text, lang).split())
    for pattern, said in PROSE[lang]:
        text = re.sub(pattern, said, text)
    # The spaces put around an inline code span, where punctuation follows it.
    # A full stop that opens a word (.csproj) keeps its space.
    text = re.sub(r" (,|\)|\.(?= |$))", r"\1", text).replace("( ", "(")
    if kind == "heading" and text and text[-1] not in ".!?:…":
        text += "."
    return text


def block_kind(tag, classes):
    if tag in HEADINGS:
        return "heading"
    if tag == "p":
        return "paragraph"
    if tag in ITEMS:
        return "item"
    if tag == "blockquote" or (tag == "div" and ALERTS & set(classes.split())):
        return "note"
    return None


class Block:
    def __init__(self, kind, depth, at):
        self.kind = kind
        self.depth = depth
        # Where the data-audio attribute goes: the offset, in the page, of the
        # bracket that closes the block's start tag.
        self.at = at
        self.said = []
        self.text = ""
        self.name = ""


class Page(HTMLParser):
    """The blocks of a built page that are read aloud, in the order of the page.

    A block is the outermost heading, paragraph, list item or alert inside the
    <article>. Any other element is walked through, a list included, so each of
    its items is a block and a block nested in a plain container is found too."""

    def __init__(self, text, lang):
        super().__init__(convert_charrefs=True)
        self.text = text
        self.lang = lang
        self.line_starts = [0] + [m.end() for m in re.finditer("\n", text)]
        self.open = []       # the names of the open elements
        self.article = None  # the depth of <article>, while inside it
        self.silent = None   # the depth of the element whose content is being skipped
        self.block = None    # the block being read
        self.code = None     # the text of the inline code span being read
        self.blocks = []
        self.feed(text)
        self.close()

    def tag_end(self):
        line, column = self.getpos()
        raw = self.get_starttag_text() or ""
        start = self.line_starts[line - 1] + column
        if self.text[start:start + len(raw)] != raw:
            raise Unreadable(f"lost track of the page at line {line}: expected {raw!r}")
        return start + len(raw) - (2 if raw.endswith("/>") else 1)

    def handle_starttag(self, tag, attrs):
        if tag in VOID:
            if tag == "br":
                self.handle_data(" ")
            return
        self.open.append(tag)
        depth = len(self.open)
        if self.article is None:
            if tag == "article":
                self.article = depth
            return
        if self.silent is not None:
            return
        if tag in SILENT:
            self.silent = depth
        elif self.block is None:
            kind = block_kind(tag, dict(attrs).get("class") or "")
            if kind:
                self.block = Block(kind, depth, self.tag_end())
        elif tag == "code":
            self.code = []

    def handle_endtag(self, tag):
        if tag in VOID or tag not in self.open:
            return
        # An element left open is closed with the one that holds it.
        while True:
            depth = len(self.open)
            closed = self.open.pop()
            self.closed(closed, depth)
            if closed == tag:
                break

    def closed(self, tag, depth):
        if self.article is None:
            return
        if depth == self.article:
            self.article = self.silent = self.block = self.code = None
            return
        if self.silent is not None:
            if depth == self.silent:
                self.silent = None
            return
        block = self.block
        if block is None:
            return
        if tag == "code" and self.code is not None:
            block.said.append(" " + spoken_code("".join(self.code), self.lang) + CODE_END)
            self.code = None
        if depth == block.depth:
            self.block = None
            block.text = spoken(block.said, block.kind, self.lang)
            # An anchor or an image alone in its paragraph says nothing.
            if len(block.text) > 2:
                self.blocks.append(block)
        elif tag in BREAKS:
            block.said.append(BREAK)

    def handle_data(self, data):
        if self.block is None or self.silent is not None:
            return
        (self.code if self.code is not None else self.block.said).append(data)


def audio_name(text, voice):
    return hashlib.sha1(f"{voice}\n{text}".encode()).hexdigest()[:16]


def site_of(lang):
    """The built site of a language: the root for English, its folder for a translation."""
    return SITE if lang == "en" else os.path.join(SITE, lang)


def language_of(page):
    """The language of a built page: the one whose folder holds it, English outside any."""
    first = os.path.relpath(os.path.abspath(page), SITE).split(os.sep)[0]
    if first == os.pardir:
        raise Unreadable(f"{page}: not a page of docs/_site")
    return first if os.path.isfile(os.path.join(DOCS, first, "docfx.json")) else "en"


def narrated_pages(lang):
    found = []
    for folder in NARRATED[lang]["pages"]:
        for root, _, files in os.walk(os.path.join(site_of(lang), folder)):
            found += [os.path.join(root, name) for name in files if name.endswith(".html")]
    return sorted(found)


def synthesize(wanted, voice, store):
    """Write the audio of each text of wanted (file name -> text) to the store.
    Returns the names that could not be synthesized, with the reason, or with
    None for the ones not tried after too many failures in a row."""
    command = shlex.split(os.environ.get("EDGE_TTS", "edge-tts"))
    if shutil.which(command[0]) is None:
        raise Unreadable(f"{command[0]} is not on the PATH: install it (uv tool install edge-tts) "
                         "or name the command in EDGE_TTS, or pass --no-synthesis")
    os.makedirs(store, exist_ok=True)

    def one(item):
        name, text = item
        out = os.path.join(store, name + ".mp3")
        # The service answers with an error now and then, and an empty file
        # with success more rarely: a few tries, further apart each time.
        for attempt in range(4):
            run = subprocess.run(command + ["--voice", voice, f"--text={text}", "--write-media", out + ".part"],
                                 capture_output=True, text=True)
            if run.returncode == 0 and os.path.getsize(out + ".part") > 200:
                os.replace(out + ".part", out)
                return None
            time.sleep(2 * (attempt + 1))
        if os.path.exists(out + ".part"):
            os.remove(out + ".part")
        reason = run.stderr.strip().splitlines()
        return name, reason[-1] if reason else f"exit code {run.returncode}"

    # When the service refuses every block (an outdated edge-tts, the service
    # down), retrying each of a thousand blocks would hold a CI job for hours:
    # after GIVE_UP blocks failed in a row, the remaining ones are not tried.
    lock = threading.Lock()
    in_a_row = 0

    # A failure is the name with its reason, or with None for a block that
    # was not tried.
    def tried(item):
        nonlocal in_a_row
        if in_a_row >= GIVE_UP:
            return item[0], None
        failure = one(item)
        with lock:
            in_a_row = in_a_row + 1 if failure else 0
        return failure

    failures = {}
    with concurrent.futures.ThreadPoolExecutor(max_workers=5) as pool:
        for count, failure in enumerate(pool.map(tried, wanted.items()), 1):
            if failure:
                failures[failure[0]] = failure[1]
            if count % 50 == 0:
                print(f"  {count} / {len(wanted)}", flush=True)
    if in_a_row >= GIVE_UP:
        print(f"  gave up after {GIVE_UP} blocks failed in a row", flush=True)
    return failures


def build(args):
    silent_blocks = 0
    for lang in [args.lang] if args.lang else sorted(NARRATED):
        voice = NARRATED[lang]["voice"]
        store = os.path.join(args.store, lang)
        pages = {}
        wanted = {}
        for path in narrated_pages(lang):
            text = STAMP.sub("", read(path))
            blocks = Page(text, lang).blocks
            for block in blocks:
                block.name = audio_name(block.text, voice)
                wanted[block.name] = block.text
            if blocks:
                pages[path] = (text, blocks)
        if not pages:
            raise Unreadable(f"{lang}: no built page to narrate under docs/{os.path.relpath(site_of(lang), DOCS)}, "
                             "build the site first")

        missing = {name: text for name, text in wanted.items()
                   if not os.path.isfile(os.path.join(store, name + ".mp3"))}
        synthesized = 0
        if missing and not args.no_synthesis:
            print(f"{lang}: {len(missing)} block(s) to synthesize with {voice}", flush=True)
            failures = synthesize(missing, voice, store)
            for name, reason in failures.items():
                if reason:
                    print(f"  {name} ({missing[name][:60]}...): {reason}")
            untried = sum(1 for reason in failures.values() if reason is None)
            if untried:
                print(f"  {untried} block(s) not tried")
            synthesized = len(missing) - len(failures)

        # The store alone says which blocks have audio. A file an earlier run
        # left in the site is not counted: nothing would put it back after
        # the site is rebuilt from scratch.
        held = {name for name in wanted if os.path.isfile(os.path.join(store, name + ".mp3"))}
        out = os.path.join(SITE, "audio", lang)
        size = 0
        if held:
            os.makedirs(out, exist_ok=True)
        for name in held:
            source = os.path.join(store, name + ".mp3")
            size += os.path.getsize(source)
            target = os.path.join(out, name + ".mp3")
            if not os.path.isfile(target) or os.path.getsize(target) != os.path.getsize(source):
                shutil.copyfile(source, target)

        stamped = 0
        for path, (text, blocks) in pages.items():
            without = 0
            # From the last block to the first: an attribute added to the page
            # moves every offset after it.
            for block in reversed(blocks):
                if block.name in held:
                    text = text[:block.at] + f' data-audio="{block.name}"' + text[block.at:]
                    stamped += 1
                else:
                    without += 1
            write(path, text)
            silent_blocks += without
            if without and held:
                print(f"docs/{os.path.relpath(path, DOCS)}: {without} of {len(blocks)} block(s) have no audio")

        if not held:
            # Nobody synthesized anything on this machine: the site is built
            # without audio, which one line says better than one per page.
            print(f"{lang}: no audio in {os.path.relpath(store)}, the pages are left without "
                  "(make docs-audio synthesizes it)")
            continue
        total = sum(len(blocks) for _, blocks in pages.values())
        print(f"{lang}: {len(pages)} page(s), {stamped} of {total} block(s) with audio, "
              f"{synthesized} synthesized, {len(held)} file(s), {size / 1e6:.1f} MB")
    return 1 if args.strict and silent_blocks else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    p_build = sub.add_parser("build", help="synthesize the missing audio and stamp the built pages")
    p_build.add_argument("--lang", choices=sorted(NARRATED), help="one language only")
    p_build.add_argument("--store", default=STORE, help="where the audio files are kept (default: docs/_audio)")
    p_build.add_argument("--no-synthesis", action="store_true",
                         help="stamp with the audio the store already holds, synthesize nothing")
    p_build.add_argument("--strict", action="store_true", help="exit 1 when a block has no audio")
    p_text = sub.add_parser("text", help="print what is read aloud for a built page (for debugging)")
    p_text.add_argument("pages", nargs="+", help="built pages of docs/_site")
    args = parser.parse_args()

    try:
        if args.command == "build":
            return build(args)
        for page in args.pages:
            lang = language_of(page)
            if lang not in NARRATED:
                raise Unreadable(f"{page}: not a built page of a narrated language ({', '.join(sorted(NARRATED))})")
            for block in Page(STAMP.sub("", read(page)), lang).blocks:
                print(f"{block.kind}\t{audio_name(block.text, NARRATED[lang]['voice'])}\t{block.text}")
        return 0
    except Unreadable as e:
        raise SystemExit(str(e)) from e


if __name__ == "__main__":
    sys.exit(main())

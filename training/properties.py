"""Finds made-up properties in a script: a property read from an object that doesn't have it. PowerShell gives an empty
value for those instead of an error, so such a script runs and shows a wrong answer.

training/properties.json lists the real properties of the objects the common MilestonePSTools commands return, read
from Milestone's own library (the MilestoneSystems.VideoOS.Platform package on nuget.org, version in the file); "added" lists the ones that
MilestonePSTools adds itself, from its documentation.
The check follows an object through a pipeline, a variable, a foreach loop and a script block. It says nothing when it
can't tell what an object is, so no problem found does not prove that a script is right.
"""
import json, re
from pathlib import Path

DATA = json.loads((Path(__file__).resolve().parent / "properties.json").read_text(encoding="utf-8"))
TYPES = {t: {p.lower() for p in ps} for t, ps in DATA["types"].items()}
for t, ps in DATA["added"].items():
    TYPES[t] |= {p.lower() for p in ps}
RETURNS = {c.lower(): t for c, t in DATA["returns"].items()}
# On every PowerShell object or list.
ALWAYS = {"count", "length", "psobject", "pstypenames", "psbase", "psadapted", "psextended"}
PAIRS = {"(": ")", "{": "}", "[": "]"}
OPERATORS = r"eq|ne|lt|gt|le|ge|like|notlike|match|notmatch|in|notin|contains|notcontains|is|isnot"
SAME = {"where-object", "where", "?", "sort-object", "sort", "tee-object"}
SHOW = {"select-object", "select", "format-table", "ft", "format-list", "fl", "group-object", "group", "measure-object", "measure"}

def pieces(code, seps):
    """Splits at the given separators, outside brackets. A line that ends in | or , goes on."""
    out, cur, depth = [], "", 0
    for ch in code:
        if ch in PAIRS:
            depth += 1
        elif ch in ")}]":
            depth -= 1
        if depth == 0 and ch in seps and not (ch == "\n" and re.search(r"[|,=]\s*$", cur)):
            out.append(cur)
            cur = ""
        else:
            cur += ch
    return [p for p in out + [cur] if p.strip()]

def block(code, at):
    """The text inside the bracket that opens at code[at], and where the bracket ends."""
    depth = 0
    for i in range(at, len(code)):
        if code[i] in PAIRS:
            depth += 1
        elif code[i] in ")}]":
            depth -= 1
            if depth == 0:
                return code[at + 1:i], i + 1
    return code[at + 1:], len(code)

class Checker:
    def __init__(self):
        self.found = []

    def use(self, kind, prop):
        if kind and prop.lower() not in TYPES[kind] | ALWAYS:
            text = f"{kind} has no property {prop}"
            if text not in self.found:
                self.found.append(text)

    def script(self, code, env):
        """Checks statements in order; returns what the last one gives."""
        last = None
        for s in pieces(code, ";\n"):
            last = self.statement(s.strip(), env)
        return last

    def statement(self, s, env):
        m = re.match(r"foreach\s*(?=\()", s, re.I)
        if m:
            head, end = block(s, m.end())
            h = re.match(r"\s*\$(\w+)\s+in\s+(.*)", head, re.I | re.S)
            inner = dict(env)
            if h:
                inner[h[1].lower()] = self.pipeline(h[2], env)
            self.blocks(s[end:], inner)
            return None
        if re.match(r"(if|while|switch|try|else|elseif|finally|catch|do|function|param|for)\b", s, re.I):
            self.blocks(s, env)
            return None
        m = re.match(r"\$(\w+)\s*=(?!=)\s*(.*)", s, re.S)
        if m:
            env[m[1].lower()] = self.pipeline(m[2], env)
            return None
        return self.pipeline(re.sub(r"^return\b", "", s, flags=re.I), env)

    def blocks(self, s, env):
        """Every bracket in a piece of code; loose text between them can use variables too."""
        i, loose = 0, ""
        while i < len(s):
            if s[i] in PAIRS:
                inside, end = block(s, i)
                kind = self.script(inside, env) if s[i] != "[" else None
                p = re.match(r"\.(\w+)(?![\w(])", s[end:])
                if p and s[i] == "(":
                    self.use(kind, p[1])
                i, loose = end, loose + " "
            else:
                loose += s[i]
                i += 1
        for v, p in re.findall(r"\$(\w+)\.(\w+)(?![\w(])", loose):
            self.use(env.get(v.lower()), p)

    def pipeline(self, code, env):
        kind = None
        for n, stage in enumerate(pieces(code, "|")):
            kind = self.stage(stage.strip(), kind, env, n == 0)
        return kind

    def stage(self, s, kind, env, first):
        if s.startswith("@{") or s.lower().startswith("[pscustomobject]"):
            self.blocks(s, env)
            return None
        m = re.fullmatch(r"\$(\w+)", s)
        if m:
            return env.get(m[1].lower())
        at = s.find("(")
        if first and at in (0, 1) and s[:at] in ("", "@", "$"):
            inside, end = block(s, at)
            if not s[end:].strip():
                return self.script(inside, env)
        m = re.match(r"([\w?%][\w-]*)", s)
        name = m[1].lower() if m else ""
        inner = {**env, "_": kind, "psitem": kind}
        if name in SAME | SHOW:
            self.blocks(s, inner)
            loose, i = "", m.end()
            while i < len(s):   # the arguments that are not in brackets
                if s[i] in PAIRS:
                    i = block(s, i)[1]
                    loose += " 0 "
                else:
                    loose += s[i]
                    i += 1
            if name in ("where-object", "where", "?"):
                w = re.match(rf"\s*(?:-Property\s+)?([A-Za-z]\w*)\s*(?:-(?:{OPERATORS})\b|-not\b|$)", loose, re.I)
                w = w or re.match(r"\s*-not\s+([A-Za-z]\w*)\s*$", loose, re.I)
                names = [w[1]] if w else []
            else:
                loose = re.sub(r"-(First|Last|Skip|Index|Width|View|GroupBy)\s+\S+", " ", loose, flags=re.I)
                names = [p for p in re.findall(r"(?<![\w$'\"*.@:-])([A-Za-z]\w*)(?![\w*.=-])", loose)]
            for p in names:
                self.use(kind, p)
            shaped = name in SHOW and (names or "@" in s or "*" in s)
            return None if shaped or name in SHOW - {"select-object", "select"} else kind
        if name in ("foreach-object", "foreach", "%"):
            if "{" in s:
                last = None
                i = s.find("{")
                while 0 <= i < len(s):
                    inside, end = block(s, i)
                    last = self.script(inside, inner)
                    i = s.find("{", end)
                return last
            w = re.match(r"[\w%-]+\s+(?:-MemberName\s+)?([A-Za-z]\w*)\s*$", s)
            if w:
                self.use(kind, w[1])
            return None
        # A command, or an expression. Its script blocks and brackets may use variables.
        self.blocks(s, env if first else inner)
        if name in RETURNS:
            kind = RETURNS[name]
            if kind == "device group member":   # cameras, unless the script works with another type
                return None if re.search(r"-Type\s+(?!Camera)", self.code, re.I) else "Camera"
            return kind
        return None

def problems(code):
    """Made-up properties in a script, such as 'CameraGroup has no property Enabled'."""
    code = re.sub(r"`\r?\n", " ", code)
    code = re.sub(r"(?m)#.*$", "", re.sub(r"@'.*?'@", "''", re.sub(r"'(?:[^'\n]|'')*'", "''", code), flags=re.S))
    # Text in double quotes can hold $( ... ), which is code; the rest of the text is not.
    code = re.sub(r'"((?:[^"`\n]|`.)*)"', lambda m: "(" + "; ".join(re.findall(r"\$\([^()]*(?:\([^()]*\)[^()]*)*\)", m[1])) + ")", code)
    code = re.sub(r"\n\s*\|", " |", code)
    c = Checker()
    c.code = code
    c.script(code, {})
    return c.found

if __name__ == "__main__":
    import sys
    import examples as ex
    bad = [(e["where"], e["command"], p) for e in ex.load() for p in problems(e["script"])]
    for b in bad:
        print(*b)
    sys.exit(1 if bad else 0)

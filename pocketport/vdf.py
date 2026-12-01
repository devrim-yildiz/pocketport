"""Valve's text KeyValues format (libraryfolders.vdf, appmanifest_*.acf): quoted keys and values,
nested with braces. Returns nested dicts; repeated keys keep the last value."""
import re

_TOKEN = re.compile(r'"((?:[^"\\]|\\.)*)"|([{}])')


def parse(text):
    stack = [{}]
    pending = None
    for m in _TOKEN.finditer(text):
        s, brace = m.group(1), m.group(2)
        if brace == "{":
            child = {}
            if pending is None:
                raise ValueError("'{' without a key")
            stack[-1][pending] = child
            stack.append(child)
            pending = None
        elif brace == "}":
            if len(stack) == 1:
                raise ValueError("unbalanced '}'")
            stack.pop()
        else:
            s = s.replace("\\\\", "\\").replace('\\"', '"')
            if pending is None:
                pending = s
            else:
                stack[-1][pending] = s
                pending = None
    if len(stack) != 1:
        raise ValueError("unbalanced '{'")
    return stack[0]

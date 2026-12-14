"""Print one decompiled Liftoff file with obfuscated identifiers aliased to the same O<n> names used in
work/liftoff.cs (map written by shorten_ids.py), strings decoded, long lines cut.
Usage: python tools/show.py work/ilspy/FlightManager.cs [start] [count]"""
import re
import subprocess
import sys

idpat = re.compile(r'_00(?:22|27)(?:_00(?:22|27)){10,}')
ids = {}
try:
    for line in open('work/liftoff_idmap.txt', encoding='utf-8'):
        v, k = line.rstrip('\n').split('\t')
        ids[k] = v
except FileNotFoundError:
    pass
src = open(sys.argv[1], encoding='utf-8', errors='replace').read()
src = idpat.sub(lambda m: ids.setdefault(m.group(0), 'X%d' % len(ids)), src)

# decode strings with the same logic as decode_strings.py
sys.path.insert(0, 'tools')
bs = chr(92)
pat = re.compile(r'O9\.O10\(\s*new byte\[\d+\]\s*\{([\d,\s]+)\}\s*,\s*new byte\[\d+\]\s*\{([\d,\s]+)\}\s*\)')


def nums(s):
    return [int(x) for x in s.split(',') if x.strip()]


def dec(m):
    k = nums(m.group(1))
    s = bytes(v ^ k[i % 64] for i, v in enumerate(nums(m.group(2)))).decode('utf-8', 'replace')
    if '' in s:
        s = s[:s.index('')]
    return '"' + s.replace('"', bs + '"').replace('\n', bs + 'n') + '"'


src = pat.sub(dec, src)
lines = src.splitlines()
start = int(sys.argv[2]) if len(sys.argv) > 2 else 1
count = int(sys.argv[3]) if len(sys.argv) > 3 else 400
for i, l in enumerate(lines[start - 1:start - 1 + count], start):
    print(f'{i}: {l[:170]}')

"""Inline Liftoff's XOR-encrypted string literals:
    O9.O10(new byte[64]{key}, new byte[N]{data})  ->  "text"
Usage: python tools/decode_strings.py <in.cs> <out.cs>   (run tools/shorten_ids.py first)
Output stays inside work/ (git-ignored)."""
import re
import sys

BS = chr(92)
pat = re.compile(r'O9\.O10\(\s*new byte\[\d+\]\s*\{([\d,\s]+)\}\s*,\s*new byte\[\d+\]\s*\{([\d,\s]+)\}\s*\)')


def nums(s):
    return [int(x) for x in s.split(',') if x.strip()]


def dec(m):
    k = nums(m.group(1))
    d = bytes(v ^ k[i % 64] for i, v in enumerate(nums(m.group(2))))
    s = d.decode('utf-8', 'replace')
    if '' in s:
        s = s[:s.index('')]
    s = s.replace(BS, BS + BS).replace('"', BS + '"').replace('\n', BS + 'n')
    return '"' + s + '"'


src = open(sys.argv[1], encoding='utf-8').read()
out, n = pat.subn(dec, src)
open(sys.argv[2], 'w', encoding='utf-8').write(out)
print(n, 'strings decoded;', len(src), '->', len(out))

"""Replace ILSpy's obfuscated identifiers (_0027_0022_... runs) with short stable aliases (O1, O2, ...).
Usage: python tools/shorten_ids.py <in.cs> <out.cs> [map.txt]
Aliases are assigned in order of first appearance, so the same input always gives the same output.
Output stays inside work/ (git-ignored)."""
import re, sys
pat = re.compile(r'_00(?:22|27)(?:_00(?:22|27)){10,}')
ids = {}
def sub(m):
    return ids.setdefault(m.group(0), 'O%d' % (len(ids) + 1))
src = open(sys.argv[1], encoding='utf-8', errors='replace').read()
out = pat.sub(sub, src)
open(sys.argv[2], 'w', encoding='utf-8').write(out)
if len(sys.argv) > 3:
    with open(sys.argv[3], 'w') as f:
        for k, v in ids.items(): f.write(f'{v}\t{k}\n')
print(len(ids), 'identifiers;', len(src), '->', len(out), 'bytes')

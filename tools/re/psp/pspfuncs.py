"""Function boundaries for the PSP EBOOT (jal targets + stack-frame prologues), plus helpers."""
import pickle, re, bisect, json
_x = pickle.load(open('eboot_xrefs.pkl', 'rb'))
CALLS, REFS = _x['calls'], _x['refs']
LINES = {}
_order = []
for line in open('eboot.asm'):
    a = int(line[:8], 16); LINES[a] = line.rstrip('\n'); _order.append(a)
starts = set(_x['starts'])
prev = []
for a in _order:
    l = LINES[a]
    if re.search(r'addiu\s+\$sp, \$sp, -', l):
        # prologue: previous 2 instructions include jr $ra (end of previous function) or nop padding
        i = bisect.bisect_left(_order, a)
        back = [LINES[_order[j]] for j in range(max(0, i-3), i)]
        if any('jr       $ra' in b for b in back) or all(' nop' in b for b in back[-1:]):
            starts.add(a)
STARTS = sorted(starts)
NAMES = {int(k, 16): v for k, v in json.load(open('psp_stub_names.json')).items()}
def func_of(a):
    i = bisect.bisect_right(STARTS, a) - 1
    return STARTS[i] if i >= 0 else None
def func_range(f):
    i = bisect.bisect_right(STARTS, f)
    return f, (STARTS[i] if i < len(STARTS) else f + 0x1000)
def callers(f):
    return sorted(set(func_of(c) for c in CALLS.get(f, [])))
def disasm(f, end=None):
    s, e = func_range(f)
    if end: e = end
    return [LINES[a] for a in _order[bisect.bisect_left(_order, s): bisect.bisect_left(_order, e)]]

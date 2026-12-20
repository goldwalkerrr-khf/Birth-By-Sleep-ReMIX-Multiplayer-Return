"""Names the PSP EBOOT's imported functions (NID -> name) using PPSSPP's HLE source tables.
Usage: python psp_nidnames.py <EBOOT.BIN> <ppsspp>/Core/HLE
Writes psp_imports.json and psp_stub_names.json (stub address -> function name) next to this script."""
import sys, os, re, glob, json, struct
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from pspelf import PspElf
eboot, hle = sys.argv[1], sys.argv[2]
nids = {}
pat = re.compile(r'\{\s*0[xX]([0-9A-Fa-f]{8})\s*,[^"\n]*?"([A-Za-z_][A-Za-z0-9_]*)"')
for f in glob.glob(os.path.join(hle, '*.cpp')):
    for m in pat.finditer(open(f, encoding='utf-8', errors='replace').read()):
        nids.setdefault(int(m.group(1), 16), m.group(2))
e = PspElf(eboot)
mi = e.sec('.rodata.sceModuleInfo')
_, _, _, _, _, _, stub, stub_end = struct.unpack_from('<HH28sIIIII', e.data, mi['off'])
o, end = e.vaddr2off(stub), e.vaddr2off(stub_end)
imports, names = {}, {}
while o < end:
    libname_p, ver, attr, entlen, varcnt, stubcnt, nids_p, stubs_p = struct.unpack_from('<IHHBBHII', e.data, o)
    lib = e.cstr(libname_p)
    for i in range(stubcnt):
        nid = e.u32(nids_p + 4 * i); addr = stubs_p + 8 * i
        imports.setdefault(lib, []).append([nid, addr])
        names['%08X' % addr] = nids.get(nid, '%s_%08X' % (lib, nid))
    o += entlen * 4
here = os.path.dirname(os.path.abspath(__file__))
json.dump(imports, open(os.path.join(here, 'psp_imports.json'), 'w'))
json.dump(names, open(os.path.join(here, 'psp_stub_names.json'), 'w'), indent=0)
print('%d libraries, %d imports, %d NID names known' % (len(imports), len(names), len(nids)))

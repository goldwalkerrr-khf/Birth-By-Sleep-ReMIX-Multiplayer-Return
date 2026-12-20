import sys, pickle, struct, re
sys.path.insert(0,'.')
from bbs import *
# Type descriptors: name string '.?AV' at TD+16
tds = {}
for m in re.finditer(rb'\.\?A[VU][^\x00]{1,200}\x00', data):
    off = m.start(); rva = off2rva(off)
    if rva is None: continue
    td_rva = rva - 16
    tds[td_rva] = m.group()[:-1].decode('latin1')
# COLs: signature 1, then offset, cdOffset, pTypeDescriptor, pClassDescriptor, pSelf ; pSelf==col rva
cols = {}
rdata = SEC['.rdata']
o0 = rdata[3]; n = rdata[4]
for off in range(o0, o0+n-24, 4):
    sig, offs, cdo, ptd, pcd, pself = struct.unpack_from('<IIIIII', data, off)
    if sig == 1 and ptd in tds and pself == off2rva(off):
        cols[pself] = (tds[ptd], offs)
# vtables: qword in .rdata equal to IMAGEBASE+col_rva ; vtable starts after
colva = {IMAGEBASE+r: r for r in cols}
vtables = {}
for off in range(o0, o0+n-8, 8):
    v = struct.unpack_from('<Q', data, off)[0]
    if v in colva:
        vt_rva = off2rva(off)+8
        name, offs = cols[colva[v]]
        # count entries: pointers into .text
        ents=[]
        p = vt_rva
        while True:
            fv = struct.unpack_from('<Q', data, rva2off(p))[0]
            if not (IMAGEBASE+SEC['.text'][1] <= fv < IMAGEBASE+SEC['.text'][1]+SEC['.text'][2]): break
            ents.append(fv); p+=8
            if (p - IMAGEBASE) in []: break
            if struct.unpack_from('<Q', data, rva2off(p))[0] in colva: break
        vtables.setdefault(name, []).append((IMAGEBASE+vt_rva, offs, ents))
pickle.dump(vtables, open('vtables.pkl','wb'))
print("typedescs", len(tds), "cols", len(cols), "classes w/ vtables", len(vtables))
for k in sorted(vtables):
    if re.search(r'NetGame|BdNetwork|NetCar|OnlineWait|MirageArena|ArenaQuest|ArenaResult|BdGame@|BdCom@|BdPlayer@|NickName|MgRrManager|TermMember|ShopMedal', k):
        for vt, offs, ents in vtables[k]:
            print("%-45s vt=%x off=%d n=%d" % (k, vt, offs, len(ents)))

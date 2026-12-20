import sys, struct, re, pickle
sys.path.insert(0,'.')
from bbs import *
# Map TD rva -> name
tds = {}
for m in re.finditer(rb'\.\?A[VU][^\x00]{1,200}\x00', data):
    rva = off2rva(m.start())
    if rva: tds[rva-16] = m.group()[:-1].decode('latin1')
cols = {}
sn, va0, vs, rp, rs = SEC['.rdata']
for off in range(rp, rp+rs-24, 4):
    sig, offs, cdo, ptd, pcd, pself = struct.unpack_from('<IIIIII', data, off)
    if sig == 1 and ptd in tds and pself == off2rva(off):
        cols[tds[ptd]] = pcd
def bases(name):
    pcd = cols.get(name)
    if pcd is None: return None
    o = rva2off(pcd)
    sig, attr, nbase, parr = struct.unpack_from('<IIII', data, o)
    out=[]
    ao = rva2off(parr)
    for i in range(nbase):
        bcd = struct.unpack_from('<I', data, ao+4*i)[0]
        bo = rva2off(bcd)
        ptd, nsub, mdisp, pdisp, vdisp, battr, pchd = struct.unpack_from('<IIiiiII', data, bo)
        out.append((tds.get(ptd,'?'), mdisp))
    return out
pat = re.compile(sys.argv[1])
for n in sorted(cols):
    if pat.search(n):
        b = bases(n)
        print(n, '->', ' : '.join("%s@%d"%(x[0].replace('.?AV','').replace('.?AU',''),x[1]) for x in b[1:]) if b else '')

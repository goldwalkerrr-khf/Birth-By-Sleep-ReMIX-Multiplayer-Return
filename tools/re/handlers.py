import sys, struct, re
sys.path.insert(0,'.')
from bbs import *
names = sys.argv[1:]
targets={}
for s in names:
    for m in re.finditer(b'\x00'+re.escape(s.encode())+b'\x00', data):
        targets[off2rva(m.start()+1)+IMAGEBASE]=s
for name in ('.rdata','.data'):
    sn, va0, vs, rp, rs = SEC[name]
    for off in range(rp, rp+rs-16, 8):
        v = struct.unpack_from('<Q', data, off)[0]
        if v in targets:
            h = struct.unpack_from('<Q', data, off+8)[0]
            print("%-28s table@%x handler=%x" % (targets[v], off2rva(off)+IMAGEBASE, h))

import sys, struct
sys.path.insert(0,'.')
from bbs import *
want = set(int(a,16) for a in sys.argv[1:])
for name in ('.rdata','.data'):
    sn, va0, vs, rp, rs = SEC[name]
    for off in range(rp, rp+rs-8, 8):
        v = struct.unpack_from('<Q', data, off)[0]
        if v in want:
            pva = off2rva(off)+IMAGEBASE
            print("%s: pointer to %x at %x" % (name, v, pva))
            for k in range(-6, 8):
                a = pva+8*k; w = q(a)
                print("     %x: %016x %s" % (a, w, ('<--' if k==0 else '')))

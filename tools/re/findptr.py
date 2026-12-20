import sys, struct
sys.path.insert(0,'.')
from bbs import *
# find qword pointers (absolute VA) to given string(s) in data sections
import re
targets = {}
for s in sys.argv[1:]:
    for m in re.finditer(re.escape(s.encode())+b'\x00', data):
        if data[m.start()-1] == 0:
            va = off2rva(m.start())+IMAGEBASE
            targets[va]=s
for name in ('.rdata','.data'):
    sn, va0, vs, rp, rs = SEC[name]
    for off in range(rp, rp+rs-8, 8):
        v = struct.unpack_from('<Q', data, off)[0]
        if v in targets:
            ptrva = off2rva(off)+IMAGEBASE
            print("%s ptr to %r at %x (%s)" % (name, targets[v], ptrva, name))
            # dump neighborhood as qwords
            for k in range(-4, 8):
                a = ptrva + 8*k
                w = q(a)
                desc=''
                if IMAGEBASE <= w < IMAGEBASE+0x12000000:
                    sec = secof(w-IMAGEBASE)
                    if sec=='.rdata':
                        st = cstr(w,40); desc = repr(st)
                    elif sec=='.text': desc='code'
                print("   %x: %016x %s" % (a, w, desc))

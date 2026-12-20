import sys, struct
sys.path.insert(0,'.')
from bbs import *
rva, sz = dirs[14]
print("CLR header dir: rva=%x size=%x" % (rva, sz))
if rva:
    o = rva2off(rva)
    cb, maj, minr, mdrva, mdsz, flags, ep = struct.unpack_from('<IHHIIII', data, o)
    print("cb=%d runtime=%d.%d metadata rva=%x size=%x flags=%x entrypoint_token=%x" % (cb, maj, minr, mdrva, mdsz, flags, ep))
    mo = rva2off(mdrva)
    sig, ma, mi, res, vlen = struct.unpack_from('<IHHII', data, mo)
    print("metadata sig=%x version=%r" % (sig, data[mo+16:mo+16+vlen].rstrip(b'\0')))
ep_rva = struct.unpack_from('<I', data, opt+16)[0]
print("AddressOfEntryPoint rva=%x section=%s" % (ep_rva, secof(ep_rva)))

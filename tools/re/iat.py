import sys, struct, pickle
sys.path.insert(0,'.')
from bbs import *
refs, calls = pickle.load(open('xrefs.pkl','rb'))
imp_rva = dirs[1][0]
off = rva2off(imp_rva)
want = sys.argv[1:]
while True:
    oft, t, fc, name, ft = struct.unpack_from('<IIIII', data, off)
    if name == 0: break
    dll = cstr(rva2off(name)+IMAGEBASE-IMAGEBASE+IMAGEBASE) if False else data[rva2off(name):data.index(b'\0', rva2off(name))].decode()
    i=0
    while True:
        v = struct.unpack_from('<Q', data, rva2off(oft)+8*i)[0]
        if v == 0: break
        if not v & (1<<63):
            fn = data[rva2off(v)+2:data.index(b'\0', rva2off(v)+2)].decode()
            if fn in want:
                slot = IMAGEBASE + ft + 8*i
                print("%s!%s IAT slot %x" % (dll, fn, slot))
                for src in refs.get(slot, []):
                    st = None
                    print("    referenced at %x" % src)
        i+=1
    off += 20

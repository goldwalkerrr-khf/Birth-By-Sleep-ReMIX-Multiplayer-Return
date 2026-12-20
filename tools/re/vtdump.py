import sys, pickle
sys.path.insert(0,'.')
from bbs import *
vts = pickle.load(open('vtables.pkl','rb'))
for name in sys.argv[1:]:
    for vt, offs, ents in vts.get(name, []):
        print("== %s vt=%x" % (name, vt))
        for i, f in enumerate(ents):
            fn = func_of(f-IMAGEBASE)
            sz = (fn[1]-fn[0]) if fn and fn[0]==f-IMAGEBASE else -1
            first = dis(f, 16, maxinsn=3)
            print("  [%2d] %x size=%5d  %s" % (i, f, sz, ' | '.join("%s %s"%(x.mnemonic,x.op_str) for x in first)))

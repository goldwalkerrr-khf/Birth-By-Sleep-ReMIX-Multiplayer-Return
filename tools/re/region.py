import sys, pickle
sys.path.insert(0,'.')
from bbs import *
refs, calls = pickle.load(open('xrefs.pkl','rb'))
lo = int(sys.argv[1],16); hi = int(sys.argv[2],16)
tot=0
for (b,e,u) in FUNCS:
    va=b+IMAGEBASE
    if lo <= va < hi:
        nref = len(set(func_of(x-IMAGEBASE)[0] for x in refs.get(va,[]) if func_of(x-IMAGEBASE)))
        # strings referenced
        strs=[]
        for ins in dis(va, e-b, maxinsn=5000):
            t = ins_target(ins)
            if t and secof(t-IMAGEBASE)=='.rdata':
                s = cstr(t,60)
                if s and len(s)>=4 and all(32<=ord(c)<127 for c in s): strs.append(s)
        tot += e-b
        print("%x size=%5d callers=%2d %s" % (va, e-b, nref, ('strs='+repr(strs[:6])) if strs else ''))
print("total bytes", tot)

import sys, pickle
sys.path.insert(0,'.')
from bbs import *
refs, calls = pickle.load(open('xrefs.pkl','rb'))
def real_start(va):
    # walk back to int3 padding / function alignment boundary
    a = va
    while True:
        b = rd(a-1,1)[0]
        if b == 0xcc and (a % 16 == 0): return a
        a -= 1
        if va - a > 0x8000: return None
def callers(va):
    out=set()
    for s in refs.get(va, []):
        out.add(s)
    return sorted(out)
if __name__ == '__main__':
    for a in sys.argv[1:]:
        va=int(a,16); st = real_start(va)
        print("addr %x -> function start %x ; callers of start:" % (va, st))
        for c in callers(st):
            cs = real_start(c)
            print("     from %x (in func %x)" % (c, cs))

import sys
sys.path.insert(0,'.')
from bbs import *
for a in sys.argv[1:]:
    va = int(a,16)
    print("==== %x" % va)
    for ins in dis_func(va):
        print("  "+fmt(ins))

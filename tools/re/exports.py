import sys, struct
import pefile
pe = pefile.PE(sys.argv[1], fast_load=True)
pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY['IMAGE_DIRECTORY_ENTRY_EXPORT']])
names = [e.name.decode() for e in pe.DIRECTORY_ENTRY_EXPORT.symbols if e.name]
print("exports:", len(names))
import re
pat = re.compile(sys.argv[2]) if len(sys.argv)>2 else None
for n in names:
    if pat is None or pat.search(n): print(n)

import os, sys, time
root = sys.argv[1]
t = time.time(); total = 0; files = 0; rows = []
def size(p):
    s = n = 0
    for d, dirs, names in os.walk(p):
        dirs[:] = [x for x in dirs if not os.path.isjunction(os.path.join(d, x)) and not os.path.islink(os.path.join(d, x))]
        for f in names:
            try: s += os.lstat(os.path.join(d, f)).st_size; n += 1
            except OSError: pass
    return s, n
for e in os.scandir(root):
    if e.is_dir(follow_symlinks=False) and not e.is_junction():
        s, n = size(e.path)
    else: s, n = e.stat(follow_symlinks=False).st_size, 1
    rows.append((s, e.name)); total += s; files += n
print(files, "files", round(total / 2**30, 1), "GiB")

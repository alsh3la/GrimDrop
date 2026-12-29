import os, sys, time, threading, collections
start = time.time(); LIMIT = 330
todo = [("C:\\", 0)]; gate = threading.Condition(); busy = 0
files = collections.Counter(); size = collections.Counter(); slow = []; tags = collections.Counter(); examples = {}; closed = 0; depth = collections.Counter()
def key(p): return "\\".join(p.split("\\")[:4])
def work():
    global busy, closed
    while True:
        with gate:
            while not todo and busy: gate.wait()
            if not todo or time.time() - start > LIMIT: gate.notify_all(); return
            path, d = todo.pop(); busy += 1
        t = time.time(); subs = []; n = s = 0; found = []
        try:
            for e in os.scandir(path):
                st = e.stat(follow_symlinks=False)
                if st.st_reparse_tag: found.append((hex(st.st_reparse_tag), e.is_dir(follow_symlinks=False), e.path))
                if st.st_file_attributes & 0x10:
                    if not st.st_reparse_tag: subs.append((e.path, d + 1))
                else: n += 1; s += st.st_size
        except OSError: closed += 1
        t = time.time() - t
        with gate:
            busy -= 1; todo.extend(subs); files[key(path)] += n; size[key(path)] += s; depth[d] += 1
            for tag, isdir, p in found: tags[tag, isdir] += 1; examples.setdefault((tag, isdir), []).append(p)
            if t > 1: slow.append((round(t, 1), n + len(subs), path))
            gate.notify_all()
ts = [threading.Thread(target=work) for _ in range(8)]; [t.start() for t in ts]; [t.join() for t in ts]
print(f"python: {time.time()-start:.0f} s, {sum(files.values())} files, {sum(size.values())/1e9:.1f} GB, {sum(depth.values())} folders, deepest {max(depth)}, closed {closed}, left {len(todo)}")
for k, v in files.most_common(25): print(f"  {v:8} files {size[k]/1e9:7.1f} GB  {k}")
for k, v in tags.items(): print("  reparse", k, v, examples[k][:6])
print("  slow", sorted(slow, reverse=True)[:15])

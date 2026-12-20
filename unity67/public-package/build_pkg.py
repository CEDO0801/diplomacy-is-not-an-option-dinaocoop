# build_pkg.py: assemble the public DinaoCoop package folder (no interop, no unity-libs, no game files).
# Usage: python -I build_pkg.py <private package dir> <out dir> [--zip]
# Inputs (all under the folder of this script):
#   pkg-src\            install.ps1, *.cmd, readmes (text files; .ps1 gets a UTF-8 BOM, .txt/.md too)
#   pkg-src\LICENSES\   licence texts and notices (copied as is)
#   build\pub\Coop\bin\Release\DinaoCoop.dll   mod DLL built without debug path
#   build\tools-src\*\out\                    the three tools built without debug info
#   build\tools-src\*\{*.cs,*.csproj}         their source (copied to tools\src)
#   hostfxr\hostfxr.dll                       .NET host resolver 6.0.x from the local Microsoft .NET install
#   CPP2IL                                    Cpp2IL built unchanged from PR #636 commit 984832ed (net472) -> tools\cpp2il
# Reference data for the hash list:
#   REF (outd4)   interop built from the Cpp2IL stand-ins, checked against the tested set -> tools\interop-expected.sha256 (MVID masked)
import hashlib
import os
import shutil
import struct
import sys
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
# folder with the net472 Cpp2IL build (see cpp2il/BUILD.md); set DINAO_CPP2IL_BIN, no default path
CPP2IL = os.environ.get("DINAO_CPP2IL_BIN", "")
REF = os.path.join(HERE, "outd4")
CPP2IL_FILES = 25
BOM = b"\xef\xbb\xbf"


def sha(b):
    return hashlib.sha256(b).hexdigest()


def masked(path):
    d = bytearray(open(path, "rb").read())
    try:
        if d[:2] == b"MZ":
            pe = struct.unpack_from("<I", d, 0x3C)[0]
            nsec = struct.unpack_from("<H", d, pe + 6)[0]
            optsz = struct.unpack_from("<H", d, pe + 20)[0]
            opt = pe + 24
            ddir = opt + (96 if struct.unpack_from("<H", d, opt)[0] == 0x10B else 112)
            secs = []
            for i in range(nsec):
                so = opt + optsz + 40 * i
                vsz, va, rsz, raw = struct.unpack_from("<IIII", d, so + 8)
                secs.append((va, vsz, raw, rsz))

            def off(rva):
                for va, vsz, raw, rsz in secs:
                    if va <= rva < va + max(vsz, rsz):
                        return raw + rva - va
                raise ValueError

            crva = struct.unpack_from("<I", d, ddir + 14 * 8)[0]
            if crva:
                co = off(crva)
                mo = off(struct.unpack_from("<I", d, co + 8)[0])
                vlen = struct.unpack_from("<I", d, mo + 12)[0]
                p = mo + 16 + vlen
                n = struct.unpack_from("<H", d, p + 2)[0]
                p += 4
                for i in range(n):
                    o, sz = struct.unpack_from("<II", d, p)
                    q = p + 8
                    e = d.index(b"\0", q)
                    name = bytes(d[q:e]).decode()
                    p = q + ((e - q + 1 + 3) & ~3)
                    if name == "#GUID" and sz >= 16:
                        d[mo + o:mo + o + 16] = b"\0" * 16
    except Exception:
        pass
    return sha(bytes(d))


def copy_text(src, dst):
    b = open(src, "rb").read()
    if b.startswith(BOM):
        b = b[3:]
    ext = os.path.splitext(dst)[1].lower()
    b = b.replace(b"\r\n", b"\n")
    if ext not in (".txt", ".md"):
        b = b.replace(b"\n", b"\r\n")  # .ps1/.cmd CRLF; readmes stay LF (as in the 0.4.3 public.2 package)
    if ext in (".ps1", ".txt", ".md"):
        b = BOM + b
    open(dst, "wb").write(b)


def main():
    priv, out = sys.argv[1], sys.argv[2]
    dozip = "--zip" in sys.argv
    if os.path.exists(out):
        shutil.rmtree(out)
    os.makedirs(out)
    # 1. files\ from the private package, without interop / unity-libs / empty folders
    for root, dirs, files in os.walk(os.path.join(priv, "files")):
        rel = os.path.relpath(root, priv)
        parts = rel.replace("/", "\\").split("\\")
        if len(parts) >= 3 and parts[1] == "BepInEx" and parts[2] in ("interop", "unity-libs"):
            dirs[:] = []
            continue
        for f in files:
            os.makedirs(os.path.join(out, rel), exist_ok=True)
            shutil.copy2(os.path.join(root, f), os.path.join(out, rel, f))
    # 2. mod DLL without debug path
    shutil.copy2(os.path.join(HERE, "build", "pub", "Coop", "bin", "Release", "DinaoCoop.dll"),
                 os.path.join(out, "files", "BepInEx", "plugins", "DinaoCoop.dll"))
    # 3. tools
    tdir = os.path.join(out, "tools")
    os.makedirs(tdir)
    rc = ('{\n  "runtimeOptions": {\n    "configProperties": {\n'
          '      "System.Reflection.Metadata.MetadataUpdater.IsSupported": false\n    }\n  }\n}\n')
    for folder, name in (("interopgen", "InteropGen"), ("fixptr", "fixptr"), ("fixlayout", "fixlayout")):
        o = os.path.join(HERE, "build", "tools-src", folder, "out")
        for ext in (".exe", ".dll"):
            shutil.copy2(os.path.join(o, name + ext), os.path.join(tdir, name + ext))
        # runtimeconfig without a framework entry: the tool runs on the runtime in files\dotnet, no installed .NET needed
        open(os.path.join(tdir, name + ".runtimeconfig.json"), "w", newline="\r\n").write(rc)
        sdir = os.path.join(tdir, "src", folder)
        os.makedirs(sdir)
        for f in sorted(os.listdir(os.path.join(HERE, "build", "tools-src", folder))):
            if f.endswith((".cs", ".csproj")):
                shutil.copy2(os.path.join(HERE, "build", "tools-src", folder, f), os.path.join(sdir, f))
    shutil.copy2(os.path.join(HERE, "hostfxr", "hostfxr.dll"), os.path.join(tdir, "hostfxr.dll"))
    cdir = os.path.join(tdir, "cpp2il")
    os.makedirs(cdir)
    if not CPP2IL or not os.path.isdir(CPP2IL):
        sys.exit("set DINAO_CPP2IL_BIN to the net472 Cpp2IL build folder (see cpp2il/BUILD.md)")
    cnames = sorted(os.listdir(CPP2IL))
    if len(cnames) != CPP2IL_FILES or any(f.lower().endswith(".pdb") for f in cnames):
        sys.exit("unexpected Cpp2IL build output: %s" % cnames)
    for f in cnames:
        shutil.copy2(os.path.join(CPP2IL, f), os.path.join(cdir, f))
    inames = sorted(os.listdir(REF))
    with open(os.path.join(tdir, "interop-expected.sha256"), "w", newline="\r\n") as fh:
        for f in inames:
            fh.write("%s *%s\n" % (masked(os.path.join(REF, f)), f))
    # 4. package text files, installer, licences
    src = os.path.join(HERE, "pkg-src")
    for root, dirs, files in os.walk(src):
        rel = os.path.relpath(root, src)
        for f in files:
            d = os.path.join(out, rel) if rel != "." else out
            os.makedirs(d, exist_ok=True)
            if rel == "." or f.lower().endswith((".ps1", ".cmd")):
                copy_text(os.path.join(root, f), os.path.join(d, f))
            else:
                shutil.copy2(os.path.join(root, f), os.path.join(d, f))  # licence texts stay byte for byte
    # 5. SHA256SUMS.txt
    lines = []
    for root, dirs, files in os.walk(out):
        dirs.sort()
        for f in sorted(files):
            p = os.path.join(root, f)
            rel = os.path.relpath(p, out).replace("\\", "/")
            lines.append("%s *./%s" % (sha(open(p, "rb").read()), rel))
    open(os.path.join(out, "SHA256SUMS.txt"), "w", newline="\n").write("\n".join(lines) + "\n")
    total = sum(os.path.getsize(os.path.join(r, f)) for r, _, fs in os.walk(out) for f in fs)
    print("files", len(lines) + 1, "bytes", total, "cpp2il files", len(cnames), "interop list", len(inames))
    if dozip:
        zp = out.rstrip("\\/") + ".zip"
        if os.path.exists(zp):
            os.remove(zp)
        base = os.path.basename(out.rstrip("\\/"))
        with zipfile.ZipFile(zp, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for root, dirs, files in os.walk(out):
                dirs.sort()
                for f in sorted(files):
                    p = os.path.join(root, f)
                    z.write(p, base + "/" + os.path.relpath(p, out).replace("\\", "/"))
        h = sha(open(zp, "rb").read())
        open(zp + ".sha256", "w", newline="\n").write("%s *%s\n" % (h, os.path.basename(zp)))
        print("zip", zp, os.path.getsize(zp), h)


main()

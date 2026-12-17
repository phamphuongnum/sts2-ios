#!/usr/bin/env python3
"""Attach pure Objective-C iOS port sources to Godot's generated Xcode project.

Godot 4.5.1's iOS export template only compiles dummy.cpp in PBXSourcesBuildPhase.
This script idempotently registers our Objective-C bridge and BYOA pack loader:

  sts2/Sts2IosBridge.m   thermal state export, AVAudioSession interruption recovery,
                         and GDTViewController-only home-indicator deferral
  sts2/Sts2PckLoader.m   external Documents/sts2.pck BYOA loader + setup UI

Keeping the app pure Obj-C/C++ (no Swift sources, no ActivityKit weak-link) avoids
pulling libswift_Concurrency.dylib (~7.7 MB) into sts2.app/Frameworks/.

Inserts into four pbxproj locations (idempotent, deterministic MD5-derived IDs):
  1. PBXBuildFile                 ("x in Sources")
  2. PBXFileReference             (SOURCE_ROOT-relative path)
  3. PBXSourcesBuildPhase.files   (references PBXBuildFile id)
  4. PBXGroup(sts2).children      (references PBXFileReference id)

Usage:
    python3 tools/patch_app_sources.py <project.pbxproj>
"""
import hashlib
import os
import re
import sys

# (repo-relative path, lastKnownFileType)
SOURCES = [
    ("sts2/Sts2IosBridge.m", "sourcecode.c.objc"),
    ("sts2/Sts2PckLoader.m", "sourcecode.c.objc"),
]

# Anchor in sts2 PBXGroup.children (dummy.cpp entry with trailing comma, no '=')
GROUP_ANCHOR = "1FF8DBB01FBA9DE1009DE660 /* dummy.cpp */,"


def fail(msg):
    sys.stderr.write("patch_app_sources: " + msg + "\n")
    sys.exit(1)


def stable_id(path, salt):
    digest = hashlib.md5((salt + ":" + path).encode("utf-8")).hexdigest()
    return digest[:24].upper()


def indent_of(line):
    return line[: len(line) - len(line.lstrip("\t"))]


def find_line(lines, needle, start=0):
    for i in range(start, len(lines)):
        if needle in lines[i]:
            return i
    return -1


def list_spans(text, opener):
    """Return character ranges of each `<opener>( ... );` list."""
    spans = []
    start = 0
    while True:
        i = text.find(opener, start)
        if i < 0:
            return spans
        depth = 0
        j = i + len(opener)
        while j < len(text):
            ch = text[j]
            if ch == "(":
                depth += 1
            elif ch == ")":
                if depth == 0:
                    break
                depth -= 1
            j += 1
        spans.append((i, j))
        start = j


def ids_in_line(nid, text, opener):
    """Return True if nid appears inside any `<opener>( ... );` list."""
    spans = list_spans(text, opener)
    if not spans:
        return False
    pos = 0
    while True:
        i = text.find(nid, pos)
        if i < 0:
            return False
        for begin, end in spans:
            if begin < i < end:
                return True
        pos = i + len(nid)


def validate(text):
    """Verify PBXFileReference vs PBXBuildFile ownership and required source entries."""
    file_refs = set(re.findall(r"^\t\t([0-9A-F]{24}) /\*.*?\*/ = \{isa = PBXFileReference;", text, re.M))
    build_files = set(re.findall(r"^\t\t([0-9A-F]{24}) /\*.*?\*/ = \{isa = PBXBuildFile;", text, re.M))
    problems = []
    for m in re.finditer(r"children = \((.*?)\);", text, re.S):
        for cid in re.findall(r"([0-9A-F]{24}) /\*", m.group(1)):
            if cid in build_files and cid not in file_refs:
                problems.append("PBXGroup.children contains PBXBuildFile id %s" % cid)
    for m in re.finditer(r"files = \((.*?)\);", text, re.S):
        for cid in re.findall(r"([0-9A-F]{24}) /\*", m.group(1)):
            if cid in file_refs and cid not in build_files:
                problems.append("build phase.files contains PBXFileReference id %s" % cid)
    for rel_path, _ in SOURCES:
        build_file_id = stable_id(rel_path, "buildfile")
        file_ref_id = stable_id(rel_path, "fileref")
        name = os.path.basename(rel_path)
        if build_file_id not in build_files:
            problems.append("%s missing PBXBuildFile declaration" % name)
        if file_ref_id not in file_refs:
            problems.append("%s missing PBXFileReference declaration" % name)
        if not ids_in_line(build_file_id, text, "files = ("):
            problems.append("%s missing from PBXSourcesBuildPhase.files" % name)
        if not ids_in_line(file_ref_id, text, "children = ("):
            problems.append("%s missing from PBXGroup.children" % name)
    return problems


def insert_sources(text):
    lines = text.split("\n")
    added = []
    for rel_path, file_type in SOURCES:
        name = os.path.basename(rel_path)
        build_file_id = stable_id(rel_path, "buildfile")
        file_ref_id = stable_id(rel_path, "fileref")
        if build_file_id in text:
            continue
        # 1) PBXBuildFile
        idx = find_line(lines, "/* End PBXBuildFile section */")
        if idx < 0:
            fail("PBXBuildFile section marker missing")
        lines.insert(idx, '\t\t%s /* %s in Sources */ = {isa = PBXBuildFile; fileRef = %s /* %s */; };'
                     % (build_file_id, name, file_ref_id, name))
        # 2) PBXFileReference (SOURCE_ROOT-relative)
        idx = find_line(lines, "/* End PBXFileReference section */")
        if idx < 0:
            fail("PBXFileReference section marker missing")
        lines.insert(idx, '\t\t%s /* %s */ = {isa = PBXFileReference; lastKnownFileType = %s; '
                          'name = %s; path = "%s"; sourceTree = SOURCE_ROOT; };'
                     % (file_ref_id, name, file_type, name, rel_path))
        # 3) Sources phase
        idx = find_line(lines, "isa = PBXSourcesBuildPhase;")
        if idx < 0:
            fail("PBXSourcesBuildPhase missing")
        open_idx = find_line(lines, "files = (", idx)
        if open_idx < 0:
            fail("Sources phase files list missing")
        anchor = find_line(lines, "/* dummy.cpp in Sources */", open_idx)
        if anchor < 0:
            fail("dummy.cpp build file anchor missing")
        ind = indent_of(lines[anchor])
        lines.insert(anchor + 1, "%s%s /* %s in Sources */," % (ind, build_file_id, name))
        # 4) sts2 group children
        anchor = find_line(lines, GROUP_ANCHOR)
        if anchor < 0:
            fail("dummy.cpp group child anchor missing")
        ind = indent_of(lines[anchor])
        lines.insert(anchor + 1, "%s%s /* %s */," % (ind, file_ref_id, name))
        added.append(name)
    return "\n".join(lines), added


def main():
    if len(sys.argv) < 2:
        fail("usage: patch_app_sources.py <project.pbxproj>")
    pbx = sys.argv[1]
    if not os.path.isfile(pbx):
        fail("not found: " + pbx)
    with open(pbx, encoding="utf-8") as fh:
        text = fh.read()

    for rel_path, _ in SOURCES:
        if not os.path.isfile(rel_path):
            fail("source file missing from the repo: " + rel_path)

    text, added = insert_sources(text)

    problems = validate(text)
    if problems:
        fail("patched result is invalid:\n  " + "\n  ".join(problems))

    with open(pbx, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(text)

    if added:
        print("sources added: " + ", ".join(added))
    else:
        print("sources already present")


if __name__ == "__main__":
    main()

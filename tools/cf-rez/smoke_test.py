"""Exercise the installed stdio server with generated resources. Python 3.9+."""
from base64 import b64decode
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
from tempfile import TemporaryDirectory
from threading import Timer


class Client:
    def __init__(self, executable, env):
        self.proc = subprocess.Popen([executable], env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                     encoding="utf-8")
        self.counter = 0
        self.timeout = Timer(120, self.proc.kill)
        self.timeout.start()

    def __enter__(self):
        return self

    def __exit__(self, *args):
        self.proc.stdin.close()
        status = self.proc.wait()
        self.timeout.cancel()
        if not args[0]:
            assert status == 0, status

    def request(self, method, params, notify=False):
        msg = dict(jsonrpc="2.0", method=method, params=params)
        if not notify:
            self.counter += 1
            msg["id"] = self.counter
        self.proc.stdin.write(json.dumps(msg) + "\n")
        self.proc.stdin.flush()
        if not notify:
            response = json.loads(self.proc.stdout.readline())
            assert response.get("id") == self.counter and "result" in response, response
            return response["result"]

    def initialize(self):
        info = self.request("initialize", dict(protocolVersion="2025-11-25", capabilities={},
                                              clientInfo=dict(name="smoke", version="1")))
        assert info["serverInfo"]["name"] == "cf-rez"
        self.request("notifications/initialized", {}, notify=True)
        self.request("ping", {})
        tools = self.request("tools/list", {})["tools"]
        assert {t["name"] for t in tools} == {
            "rez_search", "rez_list", "rez_info", "rez_extract", "model_inspect", "texture_resolve",
            "resource_preview", "table_query", "resource_dependencies", "model_export", "resource_compare",
            "format_convert"}
        return tools

    def call(self, name, error=False, **arguments):
        result = self.request("tools/call", dict(name=name, arguments=arguments))
        assert bool(result.get("isError")) == error, (name, result)
        data = json.loads(result["content"][0]["text"])
        assert data == result["structuredContent"]
        if name == "resource_preview" and not error:
            image = result["content"][1]
            assert image["type"] == "image" and image["mimeType"] == "image/png"
            png = b64decode(image["data"])
            assert png.startswith(b"\x89PNG\r\n\x1a\n") and len(png) == data["bytes"]
            assert struct.unpack_from(">II", png, 16) == (data["width"], data["height"])
        return data


def check(executable, work):
    root = work / "资源"
    (root / "ModelTextures").mkdir(parents=True)
    # RezArchiveWriter.WriteFromDirectory on one ASCII file, probe.txt containing "probe".
    archive = b64decode(
        "DQpSZXpNZ3IgVmVyc2lvbiAxIENvcHlyaWdodCAoQykgMTk5NSBNT05PTElUSCBJTkMuICAgICAgICAgICANCkxpdGhU"
        "ZWNoIFJlc291cmNlIEZpbGUgdjEuMCAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgIA0KGgEAAACtAAAARwAA"
        "AAAAAACtAAAAAAAAAAAAAAAAAAAABgAAAAAAAAABcHJvYmXv/VPpCc2DDSu3VxGzhQqStxF/TTMMSlr1U8/z1ErSityw"
        "ClhEZFl2qvetvKa2INIqmw+CPfI2k5vHwi9F9gMd26H6xCFz0w==")
    (root / "one.rez").write_bytes(archive)
    (root / "two.rez").write_bytes(archive)
    # A 2x2, 24-bit TGA and a one-column CFT referring to it.
    image = struct.pack("<BBB9xHHBB", 0, 0, 2, 2, 2, 24, 32) + bytes(range(12))
    (root / "ModelTextures/body.tga").write_bytes(image)
    table = bytearray(8718)
    table[:2] = b"su"
    struct.pack_into("<ii", table, 6, 1, 1)
    table[14:18] = b"Path"
    struct.pack_into("<i", table, 8206, 1)
    value = "ModelTextures/body.tga".encode("utf-16le")
    table += struct.pack("<iH", 42, len(value)) + value
    (root / "sample.cft").write_bytes(table)
    model = root / "sample.lta"
    model.write_bytes(b'(shape "sample" (texture-indices (0)) (mesh "body" '
                      b'(vertex ((0 0 0)(1 0 0)(0 1 0))) (uv ((0 0)(1 0)(0 1))) '
                      b'(tri-fs (0 1 2)) (texture "ModelTextures/body.tga")))')
    baseline = work / "baseline"
    baseline.mkdir()
    (baseline / "old.txt").write_bytes(b"old")
    (baseline / "sample.lta").write_bytes(b"x" * model.stat().st_size)
    (baseline / "one.rez").write_bytes(archive)
    (baseline / "other.rez").write_bytes(archive)
    output = work / "export"
    env = dict(os.environ, CFREZ_ROOT=str(root), CFREZ_CACHE=str(work / "cache"),
               CFREZ_EXPORT=str(output), CFREZ_BASELINE=str(baseline))
    with Client(executable, env) as c:
        c.initialize()
        first = c.call("rez_list", limit=1)
        assert first["nextOffset"] == 1 and first["items"][0]["path"] == "ModelTextures"
        copies = c.call("rez_search", query="probe.txt")
        assert copies["total"] == 2 and copies["skippedArchives"] == 0, copies
        packed = c.call("rez_list", archive="two.rez")["items"][0]
        assert packed["archive"] == "two.rez"
        packed_key = dict(snapshot=first["snapshot"], id=packed["id"])
        assert c.call("rez_info", **packed_key)["md5"]
        page = c.call("rez_search", query="SAMPLE .lta")
        assert page["total"] == 1 and page["snapshot"] == first["snapshot"]
        key = dict(snapshot=page["snapshot"], id=page["items"][0]["id"])
        assert c.call("rez_info", **key)["size"] == model.stat().st_size
        assert c.call("model_inspect", **key)["triangleCount"] == 1
        slot = c.call("texture_resolve", **key)["items"][0]
        assert slot["status"] == "exact" and slot["candidates"][0]["path"] == "ModelTextures/body.tga"
        texture = dict(snapshot=key["snapshot"], id=slot["candidates"][0]["id"])
        shaded = c.call("resource_preview", **key, size=128)
        plain = c.call("resource_preview", **key, size=128, textures=False)
        assert shaded["width"] == 128 and shaded["textureBindings"][0]["status"] == "exact"
        assert not plain["textureBindings"] and plain["bytes"] != shaded["bytes"]
        assert c.call("resource_preview", **texture)["width"] == 2
        c.call("resource_preview", **key, size=4096, error=True)
        cft = dict(snapshot=key["snapshot"], id=c.call("rez_search", query="sample.cft")["items"][0]["id"])
        row = c.call("table_query", **cft, column="Path", query="BODY")["rows"][0]
        assert row["recordId"] == 42 and row["values"] == ["ModelTextures/body.tga"]
        c.call("table_query", **cft, column="unknown", error=True)
        for resource in (key, cft):
            dep = c.call("resource_dependencies", **resource)["items"][0]
            assert dep["status"] == "exact" and dep["candidates"][0]["id"] == texture["id"]
        assert c.call("resource_compare", **packed_key, otherId=copies["items"][0]["id"])["status"] == "unchanged"
        assert c.call("resource_compare", **key, otherId=texture["id"])["status"] == "changed"
        diff = c.call("resource_compare", snapshot=key["snapshot"], limit=2)
        assert diff["counts"] == {"added": 2, "changed": 1, "moved": 1, "removed": 1}, diff
        assert diff["nextOffset"] == 2
        changed = c.call("resource_compare", snapshot=key["snapshot"], status="changed")
        assert changed["items"][0]["after"][0]["id"] == key["id"]
        c.call("resource_compare", **key, error=True)
        c.call("rez_extract", **key, error=True)
        c.call("model_export", **key, error=True)
        c.call("format_convert", **key, target="ltc", error=True)
        assert not output.exists()
        obj = c.call("model_export", **key, confirm=True)
        assert obj["triangleCount"] == 1 and obj["textureCount"] == 1, obj
        for field in ("objPath", "mtlPath", "bindingsPath"):
            file = Path(obj[field])
            assert file.is_relative_to(output) and file.stat().st_size
        assert "map_Kd" in Path(obj["mtlPath"]).read_text()
        c.call("model_export", **texture, confirm=True, error=True)
        assert len(list(output.iterdir())) == 1
        converted = c.call("format_convert", **texture, target="png", confirm=True)
        assert Path(converted["output"]).read_bytes().startswith(b"\x89PNG")
        workbook = c.call("format_convert", **cft, target="xlsx", confirm=True)
        assert Path(workbook["output"]).read_bytes().startswith(b"PK")
        ltc = c.call("format_convert", **key, target="ltc", storage="standard", confirm=True)
        assert Path(ltc["output"]).stat().st_size > 0
        c.call("format_convert", **key, target="../outside", confirm=True, error=True)
        assert Path(c.call("rez_extract", **packed_key, confirm=True)["output"]).read_bytes() == b"probe"
        target = Path(c.call("rez_extract", **key, confirm=True)["output"])
        assert target.parent == output and target.read_bytes() == model.read_bytes()
        c.call("rez_extract", **key, confirm=True, error=True)
        c.call("rez_search", query="x", limit=101, error=True)
        c.call("rez_info", snapshot=key["snapshot"], id=-1, error=True)
        model.write_bytes(b"changed")
        c.call("model_inspect", **key, error=True)
        cached = {p: p.stat().st_mtime_ns for p in (work / "cache").glob("*.json")}
        assert len(cached) == 4
        c.call("rez_list", refresh=True)
        assert all(p.stat().st_mtime_ns == t for p, t in cached.items())
        c.call("rez_info", **key, error=True)

    for export in ("", str(root / "unsafe")):
        with Client(executable, dict(env, CFREZ_EXPORT=export, CFREZ_BASELINE="")) as c:
            c.initialize()
            page = c.call("rez_search", query=".tga")
            item = dict(snapshot=page["snapshot"], id=page["items"][0]["id"])
            c.call("rez_extract", **item, confirm=True, error=True)
            c.call("model_export", **item, confirm=True, error=True)
            c.call("format_convert", **item, target="png", confirm=True, error=True)
            c.call("resource_compare", snapshot=page["snapshot"], error=True)
    assert not (root / "unsafe").exists()


def check_motions(executable, work):
    # Use the server's own converter to produce v25 files, including a basename-only child reference.
    root = work / "motions"
    root.mkdir()
    env = dict(os.environ, CFREZ_ROOT=str(root), CFREZ_EXPORT=str(work / "motion-output"),
               CFREZ_CACHE=str(work / "motion-cache"), CFREZ_BASELINE="")
    hierarchy = '(hierarchy (children ((transform "Root" (children ((transform "Tip")))))))'
    shape = '''(shape "body" (parent "Tip") (geometry (mesh "body"
        (vertex ((0 0 0) (1 0 0) (0 1 0))) (tri-fs (0 1 2))
        (normals ((0 0 1) (0 0 1) (0 0 1))))))'''
    clip = '''(animset "Walk" (keyframe (keyframe (times (0 100)) (values ("" "step"))))
        (anims ((anim (parent "Root") (frames (posquat (
        ((0 0 0) (0 0 0 1)) ((1 0 0) (0 0 1 0)))))))))'''
    declarations = '''(on-load-cmds (
        (add-childmodels ((child-model (filename "Motion.ltb"))))
        (anim-bindings ((anim-binding (name "Walk"))
          (anim-binding (name "Run") (translation (4 5 6)) (child-index 1))))))'''
    parent = f"(lt-model-0 {declarations} {hierarchy} {shape} {clip})"
    library = f"(lt-model-0 {hierarchy} {clip.replace('Walk', 'Run')})"
    with Client(executable, env) as c:
        c.initialize()

        def lookup(name):
            page = c.call("rez_search", query=name, refresh=True)
            assert page["total"] == 1, page
            return dict(snapshot=page["snapshot"], id=page["items"][0]["id"])

        def compile_ltb(text):
            (root / "source.lta").write_text(text, encoding="ascii")
            result = c.call("format_convert", **lookup("source.lta"), target="ltb", confirm=True)
            return Path(result["output"]).read_bytes()

        def export(status, match="named"):
            key = lookup("parent.ltb")
            options = {"externalMotions": False} if status == "disabled" else {}
            result = c.call("model_export", **key, textures=False, confirm=True, **options)
            assert result["motionLibraries"][0]["status"] == status, result
            linked = status == "linked"
            assert result["embeddedAnimationCount"] == 1 and result["externalAnimationCount"] == int(linked)
            assert result["animationCount"] == 1 + int(linked) and result["triangleCount"] == 1
            records = [json.loads(line) for line in Path(result["rigPath"]).read_text("utf-8").splitlines()]
            clips = [r for r in records if r.get("type") == "clip"]
            assert [r["name"] for r in clips] == (["Walk", "Run"] if linked else ["Walk"])
            assert json.loads(Path(result["motionsPath"]).read_text("utf-8")) == result["motionLibraries"]
            if linked:
                assert result["motionLibraries"][0]["match"] == match
                assert clips[1]["frames"][0][0][:3] == [4, 5, 6]  # parent binding translation
                children = c.call("resource_dependencies", **key)["items"]
                child = next(item for item in children if item["kind"] == "childModel")
                assert child["candidates"][0]["path"] == "A/MOTION.LTB", child

        (root / "parent.ltb").write_bytes(compile_ltb(parent))
        export("missing")
        (root / "A").mkdir()
        motion = root / "A/MOTION.LTB"
        motion.write_bytes(b"invalid")
        export("unreadable")
        motion.write_bytes(compile_ltb(library.replace("Tip", "Other")))
        export("incompatible")
        motion.write_bytes(compile_ltb(library.replace("Run", "Jump")))
        export("incompatible")
        motion.write_bytes(compile_ltb(library))
        export("linked")
        export("disabled")
        (root / "B").mkdir()
        (root / "B/motion.ltb").write_bytes(motion.read_bytes())
        export("linked")
        (root / "B/motion.ltb").write_bytes(compile_ltb(library.replace("step", "jump")))
        export("ambiguous")
        (root / "B/motion.ltb").unlink()
        (root / "parent.ltb").write_bytes(compile_ltb(parent.replace("Tip", "FvARM-bone01")))
        motion.write_bytes(compile_ltb(library.replace("Tip", "FvARM-bone")))
        export("linked", "numberedArm")
        motion.write_bytes(compile_ltb(library.replace("Tip", "Other01")))
        export("incompatible")

        for file in ("PV-MI_KUCRI_WOMAN_GR.LTB", "QV_MI_KUCRI.LTB", "pv-mi_kucri.ltb",
                     "PV-Kukri_Gold.ltb", "MI_Hammer.ltb", "QV-MI_Knife-wcg2011.LTB",
                     "PV_MI_Axe_E_Valentine10.DTX", "MissileBox.ltb", "MIN_BODY_BL.ltb", "MINE_BELL.DTX"):
            (root / file).touch()
        mi = c.call("rez_search", query="mi", refresh=True)
        assert mi["total"] == 6 and mi["items"][0]["nameHint"]["baseCandidate"], mi
        assert c.call("rez_search", query="MI 无皮肤 .LTB")["total"] == 4
        assert c.call("rez_search", query="早期的无皮肤的刀道具")["total"] == 4
        assert c.call("rez_search", query="尼泊尔")["total"] == 4
        assert c.call("rez_search", query="mi kukri")["total"] == 3
        assert c.call("rez_search", query="MI WOMAN GR")["items"][0]["nameHint"]["role"] == "pvModel"
        assert c.call("rez_search", query="mi .dtx")["items"][0]["nameHint"]["baseCandidate"] is False
        assert c.call("rez_search", query="mi", literal=True)["total"] == 9

        folder = root / "ModelTextures/PLAYERVIEW"
        folder.mkdir(parents=True)
        (folder / "PV-MI_KUCRI.DTX").touch()
        sample = root / "PV-MI_KUCRI_WOMAN_GR.lta"
        for slot in (0, 1, 2):
            sample.write_text(f'(shape "body" (texture-indices ({slot})) (mesh "body" '
                              '(vertex ((0 0 0)(1 0 0)(0 1 0))) (tri-fs (0 1 2))))', encoding="ascii")
            resolved = c.call("texture_resolve", **lookup(sample.name))["items"][0]
            if slot == 2:
                assert resolved["candidates"][0]["match"] == "miBaseTexture", resolved
            else:
                assert not resolved["candidates"], resolved


if __name__ == "__main__":
    try:
        if sys.argv[1:] == ["--check-config"]:
            config = json.loads(Path(__file__).with_name("mcp.json").read_text(encoding="utf-8"))
            server = config["mcpServers"]["cf-rez"]
            with Client(server["command"], {**os.environ, **server["env"]}) as client:
                print([tool["name"] for tool in client.initialize()])
                print(json.dumps(client.call("rez_list", limit=3)))
        else:
            exe = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent / "server/CFRez.Mcp.exe"
            with TemporaryDirectory(prefix="cf-rez-") as folder:
                check(exe.resolve(), Path(folder))
                check_motions(exe.resolve(), Path(folder))
        print("PASS")
    except Exception as exc:
        import traceback
        print("FAIL", traceback.extract_tb(exc.__traceback__)[-1], str(exc)[:600], file=sys.stderr)
        sys.exit(1)

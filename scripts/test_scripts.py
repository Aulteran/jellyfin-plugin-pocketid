#!/usr/bin/env python3
"""Tests for the scripts, the package and the workflows. Needs no servers, only temporary folders."""

import contextlib
import datetime
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import lab as lab_module  # noqa: E402
import package  # noqa: E402
import release  # noqa: E402
from lab import Lab, LabError  # noqa: E402


class LabCase(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="lab with spaces ")
        self.addCleanup(folder.cleanup)
        self.outside = Path(folder.name).resolve()
        (self.outside / "root").mkdir()
        self.lab = Lab(self.outside / "root", "12.0")
        quiet = contextlib.redirect_stdout(io.StringIO())
        quiet.__enter__()
        self.addCleanup(quiet.__exit__, None, None, None)

    def test_reset_deletes_only_the_data_folder(self):
        tool = self.lab.root / "dotnet"
        tool.mkdir()
        self.lab.prepare_data()
        lab_module.reset(self.lab)
        self.assertFalse(self.lab.data.exists())
        self.assertTrue(tool.exists())

    def test_reset_does_not_follow_links_inside_the_data_folder(self):
        precious = self.outside / "precious"
        precious.mkdir()
        (precious / "file").touch()
        self.lab.prepare_data()
        (self.lab.data / "link").symlink_to(precious)
        lab_module.reset(self.lab)
        self.assertTrue((precious / "file").exists())

    def test_reset_refuses_a_data_folder_that_is_a_link(self):
        precious = self.outside / "precious"
        precious.mkdir()
        (precious / lab_module.MARKER).touch()
        self.lab.data.symlink_to(precious)
        with self.assertRaisesRegex(LabError, "symbolic link"):
            lab_module.reset(self.lab)
        self.assertTrue(precious.exists())

    def test_reset_refuses_a_folder_it_did_not_create(self):
        self.lab.data.mkdir()
        (self.lab.data / "holiday.jpg").touch()
        with self.assertRaisesRegex(LabError, "not created by this script"):
            lab_module.reset(self.lab)
        with self.assertRaisesRegex(LabError, "did not create"):
            self.lab.prepare_data()
        self.assertTrue((self.lab.data / "holiday.jpg").exists())

    def test_reset_refuses_a_folder_outside_the_lab(self):
        self.lab.data = self.outside / "elsewhere"
        self.lab.prepare_data()
        with self.assertRaisesRegex(LabError, "not directly inside"):
            lab_module.reset(self.lab)
        self.assertTrue(self.lab.data.exists())

    def test_reset_refuses_while_running_and_stop_only_stops_its_own_process(self):
        self.lab.prepare_data()
        ours = subprocess.Popen(["/bin/sleep", "60"])
        other = subprocess.Popen(["/bin/sleep", "60"])
        self.addCleanup(other.wait)
        self.addCleanup(other.kill)
        self.addCleanup(ours.kill)
        self.record("jellyfin", ours.pid, lab_module.process_identity(ours.pid))
        # The record of a process that ended, whose number now belongs to something else.
        self.record("pocket-id", other.pid, "Mon Jan  1 00:00:00 2001 /old/pocket-id")

        with self.assertRaisesRegex(LabError, "while running: jellyfin"):
            lab_module.reset(self.lab)
        lab_module.stop(self.lab)
        self.assertIsNone(lab_module.process_identity(ours.pid))
        self.assertIsNone(other.poll())

    def record(self, name, pid, identity):
        lab_module.record_path(self.lab, name).write_text(json.dumps({"pid": pid, "identity": identity}))

    def test_the_lab_may_not_be_in_the_repository(self):
        with self.assertRaisesRegex(LabError, "outside the repository"):
            Lab(package.REPO, "12.0")

    def test_a_version_cannot_escape_the_data_folder(self):
        with self.assertRaisesRegex(LabError, "Not a Jellyfin version"):
            Lab(self.lab.root, "../..")

    def test_only_localhost_is_contacted(self):
        with self.assertRaisesRegex(LabError, "only talks to localhost"):
            lab_module.http("GET", "http://example.com/")

    def test_credentials_are_private(self):
        self.lab.prepare_data()
        self.lab.save_credentials({"a": 1})
        self.assertEqual(os.stat(self.lab.credentials_file).st_mode & 0o777, 0o600)

    def test_listeners_are_read_from_lsof(self):
        output = "p1\nf5\nPTCP\nn127.0.0.1:80\nTST=LISTEN\nf6\nPTCP\nn127.0.0.1:80->127.0.0.1:9\n" \
                 "TST=ESTABLISHED\nf7\nPUDP\nn*:1900\n"
        self.assertEqual(lab_module.parse_listeners(output), ["*:1900", "127.0.0.1:80"])

    def test_every_test_round_fails_without_tests(self):
        with mock.patch.object(lab_module, "dotnet") as dotnet:
            lab_module.lab_tests(self.lab, "Plugin")
            self.assertIn("RunConfiguration.TreatNoTestsAsError=true", dotnet.call_args.args)
            with self.assertRaisesRegex(LabError, "without tests passed"):
                lab_module.check_empty_rounds_fail(self.lab)
            dotnet.side_effect = LabError("no tests")
            lab_module.check_empty_rounds_fail(self.lab)

    def test_the_base_path_can_be_set_and_removed(self):
        file = self.lab.jellyfin_data / "config" / "network.xml"
        file.parent.mkdir(parents=True)
        file.write_text(lab_module.NETWORK_XML.format(port=1), encoding="utf-8")
        with mock.patch.object(lab_module, "stop_process"), mock.patch.object(lab_module, "start_jellyfin"):
            for path in ("/lab-base", ""):
                lab_module.restart_jellyfin(self.lab, path)
                root = lab_module.ElementTree.parse(file).getroot()
                self.assertEqual([e.text or "" for e in root.findall("BaseUrl")], [path])
                self.assertEqual(root.find("LocalNetworkAddresses/string").text, "127.0.0.1")


    def test_instances_share_no_port_and_no_data(self):
        labs = [Lab(self.lab.root, "12.0", number) for number in range(1, lab_module.MAX_INSTANCES + 1)]
        ports = [port for lab in labs for port in (lab.jellyfin_port, lab.pocketid_port, lab.cluster_port, lab.catalogue_port)]
        self.assertEqual(len(set(ports)), 4 * len(labs))
        self.assertEqual(len({lab.data for lab in labs}), len(labs))
        for wrong in (0, -1, lab_module.MAX_INSTANCES + 1):
            with self.assertRaisesRegex(LabError, "instance must be"):
                Lab(self.lab.root, "12.0", wrong)

    def test_reset_and_stop_leave_the_other_instance_alone(self):
        other = Lab(self.lab.root, "12.0", 2)
        self.lab.prepare_data()
        other.prepare_data()
        process = subprocess.Popen(["/bin/sleep", "60"])
        self.addCleanup(process.wait)
        self.addCleanup(process.kill)
        lab_module.record_path(other, "jellyfin").write_text(json.dumps(
            {"pid": process.pid, "identity": lab_module.process_identity(process.pid)}))
        lab_module.stop(self.lab)
        lab_module.reset(self.lab)
        self.assertFalse(self.lab.data.exists())
        self.assertEqual(lab_module.running_pid(other, "jellyfin"), process.pid)
        with self.assertRaisesRegex(LabError, "while running"):
            lab_module.reset(other)

    def test_dotnet_is_told_which_instance_to_use(self):
        other = Lab(self.lab.root, "12.0", 2)
        other.dotnet = Path(sys.executable)
        with mock.patch.object(lab_module.subprocess, "run") as run:
            run.return_value.returncode = 0
            lab_module.dotnet(other, "test")
        self.assertEqual(run.call_args.kwargs["env"]["POCKETID_LAB_DATA"], "data-2")

    def test_one_failed_part_fails_the_whole_and_the_others_still_finish(self):
        done = self.outside / "done"
        good = [sys.executable, "-c", f"import time; time.sleep(0.3); open({str(done)!r}, 'w')"]
        for serial in (False, True):
            done.unlink(missing_ok=True)
            with self.assertRaisesRegex(LabError, "Failed: bad"):
                lab_module.run_parts({"bad": [sys.executable, "-c", "raise SystemExit(3)"], "good": good}, serial)
            self.assertTrue(done.exists())
        lab_module.run_parts({"good": good})

    def test_two_versions_can_take_turns_on_the_same_data(self):
        newer = Lab(self.lab.root, "12.4", data_version="12.0")
        self.assertEqual(newer.jellyfin_data, self.lab.jellyfin_data)
        self.assertNotEqual(newer.jellyfin, self.lab.jellyfin)
        self.assertNotEqual(Lab(self.lab.root, "12.4").jellyfin_data, self.lab.jellyfin_data)

    def test_the_log_may_hold_refused_requests_but_no_other_error(self):
        log = self.lab.jellyfin_data / "log"
        log.mkdir(parents=True)

        def line(time, level, source):
            return f"[2026-01-31 {time}.123 +01:00] [{level}] [7] {source}: Text\n   at Somewhere()\n"

        early, refused = line("10:00:00", "FTL", "Main"), line("12:00:01", "ERR", "Jellyfin.Api.Middleware.ExceptionMiddleware")
        file = log / "log_20260131.log"
        file.write_text(early + refused, encoding="utf-8")
        lab_module.check_log(self.lab, "2026-01-31 12:00:00")
        for bad in (line("12:00:02", "ERR", "Some.Plugin"), line("12:00:02", "FTL", "Main")):
            file.write_text(early + refused + bad, encoding="utf-8")
            with self.assertRaisesRegex(LabError, "logged 1 errors"):
                lab_module.check_log(self.lab, "2026-01-31 12:00:00")

    def test_a_backup_that_is_not_ours_is_not_deleted(self):
        backup = self.outside / "backup"
        backup.mkdir()
        with self.assertRaisesRegex(LabError, "did not create it"):
            lab_module.remove_backup(self.lab, backup)
        (backup / lab_module.MARKER).touch()
        lab_module.remove_backup(self.lab, backup)
        self.assertFalse(backup.exists())


class PackageCase(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)
        self.version = package.read_meta()["version"]
        # The versions come from the lock file, so a changed dependency fails here before anything is built.
        locked = json.loads((package.PROJECT / "packages.lock.json").read_text(encoding="utf-8"))["dependencies"]["net10.0"]
        self.libraries = {}
        for name in package.read_meta()["assemblies"]:
            library = name[:-len(".dll")]
            version = self.version if library == package.NAME else locked[library]["resolved"]
            self.libraries[f"{library}/{version}"] = {"runtime": {f"lib/net10.0/{name}": {}}}
            (self.folder / name).write_text(f"{name} {version}+0123456789")
        self.write_dependencies()

    def write_dependencies(self):
        (self.folder / f"{package.NAME}.deps.json").write_text(json.dumps({"targets": {"net10.0": self.libraries}}))

    def change(self, name, text):
        """Use another text in place of one of the repository's files."""
        file = self.folder / name
        file.write_text(text, encoding="utf-8")
        patch = mock.patch.object(package, name, file)
        patch.start()
        self.addCleanup(patch.stop)

    def release(self, date="2026-01-31"):
        """Build a package whose changelog has a date, as at a release."""
        self.change("CHANGELOG", f"# Changelog\n\n## {self.version[:-2]} - {date}\n\nWhat is new.\n")
        return package.build_package(self.folder, self.folder / "out")

    def test_the_same_input_gives_the_same_zip(self):
        first = package.build_package(self.folder, self.folder / "a").read_bytes()
        second = package.build_package(self.folder, self.folder / "b").read_bytes()
        self.assertEqual(first, second)

    def test_an_unexpected_library_stops_the_build(self):
        (self.folder / "MediaBrowser.Controller.dll").touch()
        with self.assertRaisesRegex(package.PackageError, "MediaBrowser.Controller"):
            package.select_dlls(self.folder)

    def test_a_missing_library_stops_the_build(self):
        (self.folder / "Duende.IdentityModel.dll").unlink()
        with self.assertRaisesRegex(package.PackageError, "not built"):
            package.select_dlls(self.folder)

    def test_a_new_library_without_a_notice_stops_the_build(self):
        (self.folder / "New.dll").touch()
        self.libraries["New/1.0.0"] = {"runtime": {"lib/net10.0/New.dll": {}}}
        self.write_dependencies()
        meta = package.read_meta()
        with mock.patch.object(package, "read_meta", return_value={**meta, "assemblies": [*meta["assemblies"], "New.dll"]}):
            with self.assertRaisesRegex(package.PackageError, "has New.dll 1.0.0, but .* has None"):
                package.build_package(self.folder, self.folder / "out")
        self.assertFalse((self.folder / "out").exists())

    def test_an_updated_library_without_a_new_notice_stops_the_build(self):
        self.libraries["Duende.IdentityModel/99.0.0"] = self.libraries.pop(
            next(name for name in self.libraries if name.startswith("Duende.IdentityModel/")))
        self.write_dependencies()
        with self.assertRaisesRegex(package.PackageError, "has Duende.IdentityModel.dll 99.0.0"):
            package.build_package(self.folder, self.folder / "out")

    def test_a_notice_without_a_library_or_a_text_stops_the_build(self):
        text = package.NOTICES.read_text(encoding="utf-8")
        for wrong, message in (
                (text + "\n| Old.dll | 1.0 | MIT | <https://example.com> |\n", "names Old.dll"),
                (text.replace("(licenses/Apache-2.0.txt)", "(elsewhere)"), "differ: .*Apache-2.0.txt"),
                (text + "\n[x](licenses/None.txt)\n", "differ: .*None.txt")):
            with self.subTest(message):
                self.change("NOTICES", wrong)
                with self.assertRaisesRegex(package.PackageError, message):
                    package.check_notices(self.folder)

    def test_the_licences_are_complete_and_unchanged(self):
        # From https://www.gnu.org/licenses/gpl-3.0.txt and https://www.apache.org/licenses/LICENSE-2.0.txt.
        for name, expected in (
                ("GPL-3.0.txt", "3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986"),
                ("Apache-2.0.txt", "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30")):
            self.assertEqual(hashlib.sha256((package.LICENSES / name).read_bytes()).hexdigest(), expected)

    def test_the_zip_has_the_licences_and_the_changelog(self):
        with zipfile.ZipFile(package.build_package(self.folder, self.folder / "out")) as zipped:
            names = zipped.namelist()
            meta = json.loads(zipped.read("meta.json"))
        for name in ("LICENSE", "THIRD-PARTY-NOTICES.md", "licenses/GPL-3.0.txt", "licenses/Apache-2.0.txt"):
            self.assertIn(name, names)
        self.assertEqual(meta["changelog"], package.read_changelog()[2])
        self.assertNotIn("changelog", package.read_meta(), "CHANGELOG.md is the only place for it.")

    def test_the_zip_has_the_picture_that_meta_names(self):
        with zipfile.ZipFile(package.build_package(self.folder, self.folder / "out")) as zipped:
            meta = json.loads(zipped.read("meta.json"))
            self.assertEqual(meta["imagePath"], "logo.png")
            self.assertEqual(zipped.read("logo.png"), package.LOGO.read_bytes())

    def test_a_missing_picture_stops_the_build(self):
        with mock.patch.object(package, "LOGO", self.folder / "none.png"):
            with self.assertRaisesRegex(package.PackageError, "picture logo.png, which is not in the package"):
                package.build_package(self.folder, self.folder / "a")
        meta = package.read_meta()
        with mock.patch.object(package, "read_meta", return_value={**meta, "imagePath": "other.png"}):
            with self.assertRaisesRegex(package.PackageError, "picture other.png"):
                package.build_package(self.folder, self.folder / "b")
        self.assertEqual(list(self.folder.glob("*/*.zip")), [])

    def test_every_place_has_the_same_version(self):
        self.assertEqual(package.check_version(), self.version)
        guides = "".join(f.read_text(encoding="utf-8") for f in (package.REPO / "docs").glob("*.md"))
        named = set(re.findall(r"(?:PocketId_|pocketid_|\(unofficial\)_)(\d+(?:\.\d+)+)", guides))
        self.assertEqual(named, {self.version})
        # Everything that is compiled takes it from meta.json. MetadataTests compares the result.
        self.assertNotRegex((package.REPO / "Directory.Build.props").read_text(encoding="utf-8"), r"<Version>\d")

    def test_a_different_version_in_the_changelog_stops_the_build(self):
        self.change("CHANGELOG", "# Changelog\n\n## 7.0.0 - 2026-01-31\n\nText.\n")
        with self.assertRaisesRegex(package.PackageError, "newest entry in CHANGELOG.md is 7.0.0"):
            package.build_package(self.folder, self.folder / "out")

    def test_the_changelog_is_read(self):
        read = package.read_changelog("# Changelog\n\n## 2.0.0 - 2026-02-28\n\nNew.\n\n## 1.0.0 - 2026-01-31\n\nOld.\n")
        self.assertEqual(read, ("2.0.0", datetime.date(2026, 2, 28), "New."))
        self.assertIsNone(package.read_changelog("## 1.0.0 - not released yet\n\nText.")[1])
        for wrong in ("", "# Changelog", "## 1.0.0\n\nText.", "## 1.0.0 - soon\n\nText.", "## 1.0.0 - 2026-02-30\n\nText.",
                      "## 1.0.0 - 2026-01-31\n\n## 0.9.0 - 2026-01-01\n\nText."):
            with self.subTest(wrong), self.assertRaises(package.PackageError):
                package.read_changelog(wrong)

    def test_only_a_package_with_a_date_that_fits_this_source_can_be_released(self):
        archive = package.build_package(self.folder, self.folder / "out")
        if package.read_changelog()[1] is None:
            with self.assertRaisesRegex(package.PackageError, "not released yet"):
                release.check(archive)
        old = self.folder / "old" / archive.name
        old.parent.mkdir()
        shutil.copy(archive, old)
        self.assertEqual(release.check(self.release()), self.version[:-2])
        with self.assertRaisesRegex(package.PackageError, "is not the one of this source"):
            release.check(old)
        renamed = self.folder / "pocketid_9.9.9.9.zip"
        shutil.copy(self.release(), renamed)
        with self.assertRaisesRegex(package.PackageError, "called pocketid_9.9.9.9.zip"):
            release.check(renamed)
        (self.folder / f"{package.NAME}.dll").write_text("9.9.9.9+0123456789")
        with self.assertRaisesRegex(package.PackageError, "does not have version"):
            release.check(self.release())

    def test_the_repository_file_is_what_Jellyfin_reads(self):
        archive = self.release()
        url = f"https://example.com/v1/pocketid_{self.version}.zip"
        image = "https://example.com/v1/docs/assets/logo.png"
        [entry] = release.repository(archive, url, image)
        self.assertEqual(entry["guid"], package.read_meta()["guid"])
        self.assertEqual(entry["imageUrl"], image)
        self.assertEqual(entry["versions"], [{
            "version": self.version, "changelog": "What is new.", "targetAbi": package.read_meta()["targetAbi"], "sourceUrl": url,
            "checksum": hashlib.md5(archive.read_bytes()).hexdigest(), "timestamp": "2026-01-31T12:00:00Z"}])

        older = {**entry["versions"][0], "version": "0.9.10.0"}
        [both] = release.repository(archive, url, image, [{**entry, "versions": [older]}])
        self.assertEqual(both["imageUrl"], image)
        self.assertEqual([v["version"] for v in both["versions"]], [self.version, "0.9.10.0"])
        for wrong, previous, message in (
                (url, [entry], "already has"),
                (url, [{**entry, "guid": "other"}], "not one of this plugin"),
                (url, [], "not one of this plugin"),
                ("http://example.com/a.zip", None, "https"),
                ("https://example.com/a", None, "end in .zip")):
            with self.subTest(message), self.assertRaisesRegex(package.PackageError, message):
                release.repository(archive, wrong, image, previous)
        for wrong, message in (
                ("http://example.com/logo.png", "picture must begin with https"),
                ("https://example.com/other.png", "end in /logo.png"),
                ("https://example.com/notlogo.png", "end in /logo.png"),
                ("", "picture must begin with https")):
            with self.subTest(wrong), self.assertRaisesRegex(package.PackageError, message):
                release.repository(archive, url, wrong)
        release.repository(archive, url, "http://localhost:1/logo.png")

    def test_the_catalogue_of_the_lab_offers_the_older_and_then_the_current_package(self):
        (self.folder / "lab").mkdir()
        lab = Lab(self.folder / "lab", "12.0")
        lab.prepare_data()
        archive, files = self.release(), {}
        older = lab_module.older_package(lab, archive)
        for offered, expected, packed in ((older, "0.9.0.0", older), (None, self.version, archive)):
            lab_module.offer(lab, files, archive, offered)
            [entry] = json.loads(files[lab_module.CATALOGUE_PATH])
            [found] = entry["versions"]
            self.assertEqual(files[lab_module.urllib.parse.urlsplit(entry["imageUrl"]).path], package.LOGO.read_bytes())
            self.assertEqual((found["version"], found["checksum"]), (expected, package.md5(packed)))
            self.assertEqual(files[lab_module.urllib.parse.urlsplit(found["sourceUrl"]).path], packed.read_bytes())


class WorkflowCase(unittest.TestCase):
    """Rules for .github/workflows that are easy to break by a small change."""

    def workflows(self):
        files = sorted((package.REPO / ".github" / "workflows").glob("*"))
        self.assertEqual([f.name for f in files], ["build.yml", "draft-release.yml"])
        return {f.name: f.read_text(encoding="utf-8") for f in files}

    def test_only_actions_by_GitHub_pinned_to_a_commit(self):
        for name, text in self.workflows().items():
            for used in re.findall(r"uses:(.*)", text):
                with self.subTest(name, used=used):
                    self.assertRegex(used, r"^ (\./\.github/workflows/build\.yml|actions/[a-z-]+@[0-9a-f]{40}  # v\d+\.\d+\.\d+)$")

    def test_nobody_gets_more_rights_than_needed(self):
        texts = self.workflows()
        for name, text in texts.items():
            with self.subTest(name):
                self.assertIn("\npermissions:\n  contents: read\n", text)
                self.assertNotIn("pull_request_target", text)
                self.assertNotIn("workflow_run", text)
                self.assertNotIn("secrets", text)
                self.assertEqual(text.count("actions/checkout@"), text.count("persist-credentials: false"))
        self.assertEqual(re.findall(r"\S+: write", "".join(texts.values())), ["contents: write"])
        # The job that may write is the last one, does not check out the source and starts by hand only.
        last = texts["draft-release.yml"].partition("\n  draft:\n")[2]
        self.assertIn("contents: write", last)
        self.assertNotIn("checkout", last)
        self.assertNotIn("python", last)
        self.assertRegex(texts["draft-release.yml"], r"\non:\n  workflow_dispatch:\n\npermissions:")

    def test_a_release_is_only_ever_a_draft(self):
        text = self.workflows()["draft-release.yml"]
        self.assertEqual(re.findall(r"gh release (?:create|edit|upload|delete).*", text),
                         ['gh release create "v$VERSION" --draft --target "$GITHUB_SHA" --title "$VERSION" \\'])

    def test_the_draft_names_the_picture_at_the_tag_of_the_release(self):
        self.assertIn('--image "https://raw.githubusercontent.com/$GH_REPO/v$VERSION/docs/assets/logo.png"',
                      self.workflows()["draft-release.yml"])
        self.assertTrue(package.LOGO.is_file())
        self.assertEqual(package.LOGO.relative_to(package.REPO).as_posix(), "docs/assets/logo.png")

    def test_no_value_is_put_into_a_command_by_the_workflow_itself(self):
        # ${{ }} in a command is replaced before the shell reads it, so a branch's name could be a command.
        for name, text in self.workflows().items():
            commands, indent = [], None
            for line in text.splitlines():
                depth = len(line) - len(line.lstrip())
                if re.match(r"\s*(- )?run:", line):
                    indent = depth
                    commands.append(line)
                elif indent is not None and (not line.strip() or depth > indent):
                    commands.append(line)
                else:
                    indent = None
            with self.subTest(name):
                self.assertGreater(len(commands), 5)
                self.assertNotIn("${{", "\n".join(commands))


if __name__ == "__main__":
    unittest.main()

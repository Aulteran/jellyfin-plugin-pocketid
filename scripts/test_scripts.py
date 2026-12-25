#!/usr/bin/env python3
"""Safety tests for lab.py and package.py. Needs no servers, only temporary folders."""

import contextlib
import io
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import lab as lab_module  # noqa: E402
import package  # noqa: E402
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
        ports = [port for lab in labs for port in (lab.jellyfin_port, lab.pocketid_port, lab.cluster_port)]
        self.assertEqual(len(set(ports)), 3 * len(labs))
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


class PackageCase(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)
        for name in package.read_meta()["assemblies"]:
            (self.folder / name).write_text(name)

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


if __name__ == "__main__":
    unittest.main()

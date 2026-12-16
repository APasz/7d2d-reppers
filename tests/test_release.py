from __future__ import annotations

from contextlib import ExitStack
import io
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from scripts import release


class GameConfigTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        self.config = self.directory / "release.json"
        self.game = self.directory / "game with spaces"
        self.game.mkdir()

    def write_config(self, document: object) -> None:
        self.config.write_text(json.dumps(document), encoding="utf-8")

    def test_loads_ordered_installations_relative_to_config(self) -> None:
        self.write_config({"games": [self.game.name, str(self.game), "."]})
        self.assertEqual(release.load_games(self.config), [self.game, self.game, self.directory])

    def test_expands_home_directory(self) -> None:
        self.assertEqual(release.parse_game_directory("~", self.directory), Path.home().resolve())

    def test_rejects_invalid_config(self) -> None:
        invalid_documents: tuple[object, ...] = (
            [], {}, {"games": []}, {"games": {}}, {"games": [], "extra": True},
            {"games": [None]}, {"games": [True]}, {"games": [42]},
            {"games": [{"directory": "."}]}, {"games": [""]},
            {"games": ["  "]}, {"games": ["missing"]}, {"games": ["release.json"]},
        )
        for document in invalid_documents:
            with self.subTest(document=document):
                self.write_config(document)
                with self.assertRaises(ValueError):
                    release.load_games(self.config)

    def test_reports_missing_or_malformed_config_without_releasing(self) -> None:
        for contents in (None, "{invalid JSON"):
            with self.subTest(contents=contents):
                if contents is not None:
                    self.config.write_text(contents, encoding="utf-8")
                with (
                    patch.object(release, "DEFAULT_CONFIG", self.config),
                    patch("sys.argv", ["release.py", "--prepare-only"]),
                    patch("sys.stderr", new_callable=io.StringIO) as errors,
                    patch.object(release, "release") as publish,
                ):
                    self.assertEqual(release.main(), 1)
                    self.assertIn("Release failed:", errors.getvalue())
                    publish.assert_not_called()

    def test_main_uses_default_or_explicit_config(self) -> None:
        self.write_config({"games": ["."]})
        for options in ([], ["--config", str(self.config)]):
            with (
                self.subTest(options=options),
                patch.object(release, "DEFAULT_CONFIG", self.config),
                patch("sys.argv", ["release.py", "--prepare-only", *options]),
                patch.object(release, "release") as publish,
            ):
                self.assertEqual(release.main(), 0)
                publish.assert_called_once_with([self.directory], True)

    def test_cli_games_override_missing_config(self) -> None:
        with (
            patch.object(release, "DEFAULT_CONFIG", self.config),
            patch("sys.argv", ["release.py", "--prepare-only", "--game", str(self.game), "--game", str(self.directory)]),
            patch.object(release, "release") as publish,
        ):
            self.assertEqual(release.main(), 0)
            publish.assert_called_once_with([self.game, self.directory], True)

    def test_config_and_cli_games_are_mutually_exclusive(self) -> None:
        with (
            patch("sys.argv", ["release.py", "--config", str(self.config), "--game", str(self.game)]),
            patch("sys.stderr", new_callable=io.StringIO),
            self.assertRaises(SystemExit) as error,
        ):
            release.main()
        self.assertEqual(error.exception.code, 2)


class PackageTests(unittest.TestCase):
    def test_rejects_mismatched_metadata_or_untested_dll(self) -> None:
        with TemporaryDirectory() as directory:
            package = Path(directory) / "Reppers.zip"
            for metadata, assembly, valid in (
                ('<Version value="0.3.0" />', b"tested DLL", True),
                ('<Version value="0.0.0" />', b"tested DLL", False),
                ("", b"tested DLL", False),
                ('<Version value="0.3.0" />', b"different DLL", False),
            ):
                with self.subTest(metadata=metadata, assembly=assembly):
                    with ZipFile(package, "w") as archive:
                        archive.writestr("Reppers/ModInfo.xml", f"<xml>{metadata}</xml>")
                        archive.writestr("Reppers/Reppers.dll", assembly)
                    if valid:
                        release.verify_package(package, "0.3.0", b"tested DLL", "Reppers.dll")
                    else:
                        with self.assertRaises(ValueError):
                            release.verify_package(package, "0.3.0", b"tested DLL", "Reppers.dll")


class PrepareTests(unittest.TestCase):
    def test_description_failure_prevents_building(self) -> None:
        with (
            patch.object(release, "generate_descriptions", side_effect=ValueError("Invalid description")),
            patch.object(release, "build") as build,
            self.assertRaisesRegex(ValueError, "Invalid description"),
        ):
            release.prepare([Path("/game")], "0.3.0")
        build.assert_not_called()

    def test_each_runtime_checks_the_same_dll_and_detects_undead_legacy(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            assembly = root / "Reppers.dll"
            assembly.write_bytes(b"production DLL")
            games = [root / "vanilla", root / "legacy"]
            legacy = games[1] / "Mods/UndeadLegacy/UndeadLegacy.dll"
            legacy.parent.mkdir(parents=True)
            legacy.write_bytes(b"UL")
            package = root / "Reppers.zip"

            def property_value(name: str, project: Path, game: Path) -> str:
                values = {
                    "TargetPath": assembly if project == release.PROJECT else root / "Reppers.Tests.dll",
                    "GameManagedDir": game / "managed",
                    "HarmonyDir": game / "harmony",
                    "UndeadLegacyAssembly": game / "Mods/UndeadLegacy/UndeadLegacy.dll",
                    "PackagePath": package,
                }
                return str(values[name])

            with (
                patch.object(release, "generate_descriptions") as descriptions,
                patch.object(release, "build") as build,
                patch.object(release, "run") as run,
                patch.object(release, "property_value", side_effect=property_value),
                patch.object(release, "verify_package") as verify,
            ):
                self.assertEqual(release.prepare(games, "0.3.0"), package)
                descriptions.assert_called_once_with()
                production_builds = [call.args for call in build.call_args_list if call.args[0] == release.PROJECT]
                self.assertEqual(production_builds, [
                    (release.PROJECT, games[0]), (release.PROJECT, games[0], "-t:PackageModlet"),
                ])
                for index, game in enumerate(games):
                    build.assert_any_call(release.TEST_PROJECT, game, "-p:BuildProjectReferences=false")
                    self.assertEqual(run.call_args_list[index].args, (
                        "dotnet", str(root / "Reppers.Tests.dll"),
                        str(game / "managed/Assembly-CSharp.dll"), str(game / "harmony/0Harmony.dll"),
                        str(assembly), *([str(legacy)] if index == 1 else []),
                    ))
                verify.assert_called_once_with(package, "0.3.0", b"production DLL", "Reppers.dll")

    def test_changed_production_dll_prevents_packaging(self) -> None:
        with TemporaryDirectory() as directory:
            root = Path(directory)
            assembly = root / "Reppers.dll"
            assembly.write_bytes(b"production DLL")
            with (
                patch.object(release, "generate_descriptions"),
                patch.object(release, "build") as build,
                patch.object(release, "property_value", return_value=str(assembly)),
                patch.object(release, "run", side_effect=lambda *args: assembly.write_bytes(b"changed DLL")),
                patch.object(release, "verify_package") as verify,
                self.assertRaisesRegex(ValueError, "unchanged production DLL"),
            ):
                release.prepare([root], "0.3.0")
            self.assertEqual(build.call_count, 2)
            verify.assert_not_called()


class TagTests(unittest.TestCase):
    def test_remote_annotated_tag_uses_peeled_commit(self) -> None:
        with patch.object(release, "run", return_value="tag-object\trefs/tags/v0.3.0\ncommit\trefs/tags/v0.3.0^{}"):
            self.assertTrue(release.matching_tag_exists("v0.3.0", "commit", "origin"))

    def test_lightweight_tag_and_missing_tag(self) -> None:
        for output, exists in (("commit\trefs/tags/v0.3.0", True), ("", False)):
            with self.subTest(output=output), patch.object(release, "run", return_value=output):
                self.assertEqual(release.matching_tag_exists("v0.3.0", "commit", "origin"), exists)

    def test_rejects_conflicting_local_and_remote_tags(self) -> None:
        for remote, outputs in ((None, ["v0.3.0", "other"]), ("origin", ["other\trefs/tags/v0.3.0"])):
            with self.subTest(remote=remote), patch.object(release, "run", side_effect=outputs):
                with self.assertRaisesRegex(ValueError, "different commit"):
                    release.matching_tag_exists("v0.3.0", "commit", remote)


class CleanTreeTests(unittest.TestCase):
    def test_rejects_tracked_and_untracked_changes(self) -> None:
        for status in (" M README.md", "?? new-file"):
            with self.subTest(status=status), patch.object(release, "run", return_value=status) as run:
                with self.assertRaisesRegex(ValueError, "Commit or stash"):
                    release.require_clean_tree()
                run.assert_called_once_with("git", "status", "--porcelain=v1", "--untracked-files=all", capture=True)

    def test_checks_head_did_not_change(self) -> None:
        with patch.object(release, "run", side_effect=["", "commit"]):
            self.assertEqual(release.require_clean_tree("commit"), "commit")
        with patch.object(release, "run", side_effect=["", "other"]):
            with self.assertRaisesRegex(ValueError, "HEAD changed"):
                release.require_clean_tree("commit")


class ReleaseTests(unittest.TestCase):
    def setUp(self) -> None:
        context = ExitStack()
        self.addCleanup(context.close)
        self.games = [Path("/game")]
        self.package = Path("/dist/Reppers-0.3.0.zip")
        self.run = context.enter_context(patch.object(release, "run", return_value="owner/repo"))
        self.property = context.enter_context(patch.object(
            release, "property_value", side_effect=lambda name, *_: "0.3.0" if name == "Version" else "Reppers",
        ))
        self.prepare = context.enter_context(patch.object(release, "prepare", return_value=self.package))
        self.clean = context.enter_context(patch.object(release, "require_clean_tree", return_value="commit"))
        self.tags = context.enter_context(patch.object(release, "matching_tag_exists", return_value=False))

    def mutations(self) -> list[tuple[str, ...]]:
        return [
            call.args for call in self.run.call_args_list
            if call.args[:2] in (("git", "tag"), ("git", "push"), ("gh", "release"))
        ]

    def test_prepare_only_has_no_git_or_github_access(self) -> None:
        release.release(self.games, prepare_only=True)
        self.prepare.assert_called_once_with(self.games, "0.3.0")
        self.run.assert_not_called()
        self.clean.assert_not_called()

    def test_requires_installations_and_stable_version_before_building(self) -> None:
        with self.assertRaisesRegex(ValueError, "At least one"):
            release.release([], prepare_only=True)
        for version in ("0.3", "v0.3.0", "0.3.0-beta", "00.3.0"):
            with self.subTest(version=version):
                self.property.side_effect = None
                self.property.return_value = version
                with self.assertRaisesRegex(ValueError, "stable major.minor.patch"):
                    release.release(self.games, prepare_only=False)
        self.prepare.assert_not_called()
        self.assertEqual(self.mutations(), [])

    def test_failed_checks_do_not_tag_or_publish(self) -> None:
        self.prepare.side_effect = subprocess.CalledProcessError(1, ["dotnet", "checks.dll"])
        with self.assertRaises(subprocess.CalledProcessError):
            release.release(self.games, prepare_only=False)
        self.assertEqual(self.mutations(), [])

    def test_working_tree_change_during_build_does_not_publish(self) -> None:
        self.clean.side_effect = ["commit", ValueError("HEAD changed")]
        with self.assertRaisesRegex(ValueError, "HEAD changed"):
            release.release(self.games, prepare_only=False)
        self.assertEqual(self.mutations(), [])

    def test_creates_matching_tag_and_uploads_only_the_verified_archive(self) -> None:
        release.release(self.games, prepare_only=False)
        self.assertEqual(self.mutations(), [
            ("git", "tag", "-a", "v0.3.0", "commit", "-m", "Reppers 0.3.0"),
            ("git", "push", "owner/repo", "refs/tags/v0.3.0:refs/tags/v0.3.0"),
            ("gh", "release", "create", "v0.3.0", str(self.package), "--repo", "owner/repo",
             "--verify-tag", "--generate-notes", "--title", "Reppers 0.3.0"),
        ])

    def test_existing_tags_can_be_reused_without_recreating_them(self) -> None:
        for local_tag in (False, True):
            with self.subTest(local_tag=local_tag):
                self.tags.side_effect = [local_tag, True]
                self.run.reset_mock()
                release.release(self.games, prepare_only=False)
                self.assertEqual([call[:3] for call in self.mutations()], [("gh", "release", "create")])


if __name__ == "__main__":
    unittest.main()

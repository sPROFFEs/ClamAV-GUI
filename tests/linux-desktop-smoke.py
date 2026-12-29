"""Run under X11 or xvfb-run after a Release build. Uses a private test database."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time


def main():
    app = Path(__file__).resolve().parents[1] / "src/ClamAVGui.App/bin/Release/net8.0/ClamAVGui.App.dll"
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        data = root / "clamav-gui"
        db = root / "offline database"
        data.mkdir()
        db.mkdir()
        (data / "settings.json").write_text(json.dumps({
            "CustomDatabaseDirectory": str(db),
            "MoveToQuarantine": True,
        }))
        # A headless task must report invalid settings without replacing the file.
        env = dict(os.environ, XDG_DATA_HOME=temp, XDG_CACHE_HOME=temp)
        settings_path = data / "settings.json"
        saved = settings_path.read_bytes()
        settings_path.write_text("{bad")
        check = subprocess.run(["dotnet", app, "--update-definitions"], cwd=temp, env=env,
                               capture_output=True, timeout=15)
        assert check.returncode == 1 and settings_path.read_text() == "{bad", check
        settings_path.write_bytes(saved)
        subprocess.run(["dotnet", app, "--update-definitions"], cwd=temp, env=env, check=True, timeout=15)
        fixture = root / "test file ü.txt"
        content = b"ClamAV GUI harmless smoke test fixture"
        fixture.write_bytes(content)
        digest = hashlib.sha256(content).hexdigest()
        (db / "local.hsb").write_text(f"{digest}:{len(content)}:Local.Gui.Fixture\n")
        clean = root / "clean.txt"
        clean.write_text("ordinary text")
        process = subprocess.Popen(["dotnet", app, "--scan", fixture.name, clean.name], cwd=temp, env=env)
        try:
            history = data / "history.json"
            deadline = time.monotonic() + 40
            while not history.exists():
                if process.poll() is not None:
                    raise RuntimeError(f"Desktop exited early with code {process.returncode}")
                if time.monotonic() >= deadline:
                    raise TimeoutError("Desktop did not write the scan report")
                time.sleep(0.2)
            report = json.loads(history.read_text())[0]["Report"]
            assert report["Statistics"]["ScannedFiles"] == "2", report
            assert not report["Errors"], report
            detection, = report["Detections"]
            assert detection["FilePath"] == str(fixture) and detection["Quarantined"], report
            assert not fixture.exists() and clean.read_text() == "ordinary text"
            entry, = json.loads((data / "Quarantine/quarantine.json").read_text())
            assert entry["OriginalPath"] == str(fixture)
            assert entry["FileHashSha256"] == digest
            assert Path(entry["QuarantinePath"]).read_bytes() == content
            print("Desktop scan, detection, report and quarantine passed.")
        finally:
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()


if __name__ == "__main__":
    main()

"""Smoke-test the published calibration CLI without opening a real optical drive."""

import subprocess
import sys
import tempfile
from pathlib import Path


def check(exe: Path) -> None:
    with tempfile.TemporaryDirectory() as temp:
        work = Path(temp)

        def run(*args, success=True):
            result = subprocess.run([exe, *args], cwd=work, encoding="utf-8", errors="replace",
                                    capture_output=True, timeout=45)
            if (result.returncode == 0) != success:
                raise RuntimeError(f"{args}: exit {result.returncode}\n{result.stdout}\n{result.stderr}")
            return result

        assert "auto-calibrate" in run("--help").stdout
        assert "--device" in run("auto-calibrate", "--help").stdout
        run("calibration-image", "--media", "cd", "--sectors", "50000", "--output", "test disc.iso")
        iso = work / "test disc.iso"
        assert iso.stat().st_size == 50000 * 2048
        with iso.open("rb") as data:
            data.seek(16 * 2048)
            pvd = data.read(2048)
        assert pvd[1:6] == b"CD001" and pvd[40:72].strip() == b"DISCPROBE_RANDOM"
        assert int.from_bytes(pvd[80:84], "little") == 50000
        duplicate = run("calibration-image", "--media", "cd", "--sectors", "50001",
                        "--output", "test disc.iso", success=False)
        assert "Output already exists" in duplicate.stderr and iso.stat().st_size == 50000 * 2048
        run("calibration-image", "--media", "dvd", "--sectors", "500001", "--output", "invalid.iso",
            success=False)
        assert not (work / "invalid.iso").exists()
        if sys.platform in ("darwin", "linux"):
            missing = "/dev/disk999999" if sys.platform == "darwin" else "/dev/sr999999"
            result = run("auto-calibrate", "--device", missing, "--output", "preset.json", success=False)
            expected = "not found" if sys.platform == "darwin" else "Cannot open"
            assert expected in result.stderr, result.stderr
            assert not (work / "preset.json").exists()
        print("Calibration CLI package smoke test passed.")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(strict=True))

"""Smoke-test the published calibration CLI without opening a real optical drive."""

import json
import math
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
        assert "--completion-sectors" in run("auto-calibrate", "--help").stdout
        assert "--trace" in run("calibration-refit", "--help").stdout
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
        check_dvd_refit(run, work)
        print("Calibration CLI package smoke test passed.")


def check_dvd_refit(run, work: Path) -> None:
    """Simulate a drive that reports completion one ECC block late."""
    sectors = 2295104
    mm_per_sector = 38688 * 133.3e-6
    inner, outer = 24.15, 57.9
    slope = (outer ** 2 - inner ** 2) / (sectors * mm_per_sector)
    shift = slope * 16 * mm_per_sector
    biased_inner, biased_outer = math.sqrt(inner ** 2 + shift), math.sqrt(outer ** 2 + shift)
    reference = (sectors // 2) // 16 * 16

    def angle(radius_at_start, arc):
        radius = math.sqrt(radius_at_start ** 2 + slope * arc)
        return 360 * arc / (math.pi * (radius + radius_at_start))

    anchor = angle(inner, (reference + 32) * mm_per_sector)

    def point(fraction):
        sector = int(fraction * sectors) // 16 * 16
        degrees = angle(inner, (sector + 32) * mm_per_sector) - anchor
        return {"sector": sector, "angleDegrees": degrees, "sigmaDegrees": 0.1}

    fit = [point(0.025 + i * 0.044) for i in range(22)]
    record = {
        "version": 1, "id": "cb723645-2a7a-48a1-b4d0-085b300d4664", "capturedAt": "2026-12-08T00:00:00Z",
        "driveName": "Simulated DVD", "transport": "Fixture", "usableSectors": sectors - 16,
        "measurement": {
            "family": 0, "completionOffsetSectors": 0, "referenceSector": reference,
            "geometry": {
                "totalSectors": sectors, "innerRadiusMm": biased_inner, "outerRadiusMm": biased_outer,
                "pitchLinear": 0, "pitchQuadratic": 0, "pitchCubic": 0, "fitRmsDeg": 0, "repeatErrorDeg": 0,
                "minMeasuredRadiusMm": 24.8, "maxMeasuredRadiusMm": 57.0, "points": len(fit),
                "rotation": {"speedKbps": 5540, "cacheMode": "FUA", "rpm": 3200,
                             "worstJitterDeg": 0, "periodSpreadPercent": 0},
            },
            "fitPoints": fit, "verificationPoints": [point(value) for value in (0.17, 0.64, 0.89)],
        },
    }
    measurement = work / "sample.dvd-offset.json"
    measurement.write_text(json.dumps(record), encoding="utf-8")
    args = ["--measurement", measurement.name]

    def assert_corrected(output):
        saved = json.loads((work / output).read_text(encoding="utf-8"))["dvdPresets"][0]
        assert abs(saved["innerRadiusMm"] - inner) < 0.0001
        assert saved["usableSectors"] == sectors - 16
        assert "+16 sectors" in saved["description"]

    bad = run("calibration-refit", *args, "--completion-sectors", "15", "--output", "bad.json", success=False)
    assert "--completion-sectors must be" in bad.stderr and not (work / "bad.json").exists()
    original = measurement.read_bytes()
    run("calibration-refit", *args, "--completion-sectors", "+16", "--output", "corrected.json")
    assert_corrected("corrected.json")
    duplicate = run("calibration-refit", *args, "--completion-sectors", "16", "--output", "corrected.json", success=False)
    assert "Output already exists" in duplicate.stderr

    run("calibration-check", *args, "--output", "check.calibration.json")
    check = json.loads((work / "check.calibration.json").read_text(encoding="utf-8"))
    target = check["target"]
    assert target["parameters"]["usableSectors"] == sectors - 16
    duplicate_paths = run("calibration-check", *args, "--output", "pair.iso", "--iso", "pair.iso", success=False)
    assert "paths must be different" in duplicate_paths.stderr and not (work / "pair.iso").exists()

    def pixels(radius, radians):
        return {"x": 600 + 8 * radius * math.cos(radians), "y": 600 + 8 * radius * math.sin(radians)}

    def rim(radius):
        return [pixels(radius, i * math.pi / 4) for i in range(8)]

    arm = []
    for i in range(16):
        source_radius = biased_inner + (biased_outer - biased_inner) * (0.08 + i * 0.056)
        arc = (source_radius ** 2 - biased_inner ** 2) / slope
        radial_offset = math.radians(angle(inner, arc) - angle(biased_inner, arc))
        arm.append(pixels(math.sqrt(inner ** 2 + slope * arc), radial_offset + 0.73))
    trace = {"targetId": target["id"], "physicalOuterRadiusMm": 60, "outerBoundary": rim(60),
             "holeBoundary": rim(7.5), "armPixels": arm}
    (work / "pixels.json").write_text(json.dumps(trace), encoding="utf-8")
    result = run("calibration-refit", *args, "--check", "check.calibration.json",
                 "--trace", "pixels.json", "--output", "photo-corrected.json")
    assert "Photo RMS" in result.stdout
    assert_corrected("photo-corrected.json")
    assert measurement.read_bytes() == original

    # Use a short writable span to exercise the real ISO writer without publishing a full DVD image in CI.
    record["usableSectors"] = 65536
    (work / "short.dvd-offset.json").write_text(json.dumps(record), encoding="utf-8")
    run("calibration-check", "--measurement", "short.dvd-offset.json",
        "--output", "short.calibration.json", "--iso", "short.iso")
    assert (work / "short.iso").stat().st_size == 65536 * 2048
    assert (work / "short.calibration.json").exists()


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(strict=True))

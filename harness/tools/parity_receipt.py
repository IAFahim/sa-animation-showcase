COVERAGE = ("expected_bone_samples", "compared_bone_samples", "invalid_bone_samples")
LIMITS = ("max_bone_rot_deg", "max_bone_pos_cm", "mean_bone_rot_deg", "mean_bone_pos_cm")


def within_limit(value):
    return type(value) in (int, float) and 0 <= value <= 1


def valid_clip(row, coverage_required):
    if not isinstance(row, dict) or row.get("status") != "PASS":
        return False
    if not all(within_limit(row.get(key)) for key in LIMITS):
        return False
    if "sa_hips_travel_cm" in row and not within_limit(row["sa_hips_travel_cm"]):
        return False
    if not coverage_required:
        return True
    expected, compared, invalid = (row.get(key) for key in COVERAGE)
    frames = row.get("frame_count")
    return (all(type(n) is int for n in (expected, compared, invalid))
            and type(frames) is int and frames > 0 and expected >= frames
            and expected % frames == 0 and expected == compared and invalid == 0)


def parity_failures(clips):
    # Earlier recorder versions did not emit the coverage fields. A new report
    # cannot combine those legacy rows with measured coverage.
    coverage_required = any(isinstance(row, dict) and any(key in row for key in COVERAGE)
                            for row in clips)
    return [row for row in clips if not valid_clip(row, coverage_required)]


def checked_clips(report, source):
    clips = report.get("clips") if isinstance(report, dict) else None
    if not isinstance(clips, list) or not clips:
        raise RuntimeError(f"Parity gate failed in {source}: missing clip list")
    failing = parity_failures(clips)
    if failing:
        names = ", ".join(repr(row.get("clip")) if isinstance(row, dict) else "<malformed>"
                          for row in failing)
        raise RuntimeError(f"Parity gate failed in {source}: {names}")
    return clips

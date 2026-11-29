from datetime import datetime, timezone
import re
import subprocess

Import("env")

def run_git(args):
    # None if git is missing or the command fails - callers fall back.
    try:
        ret = subprocess.run(["git"] + args, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
    except OSError:
        return None
    if ret.returncode != 0:
        return None
    return ret.stdout.strip()

def get_firmware_version():
    # Semantic version, because the PC monitor (XboxPostcodeMonitor) parses
    # MAJOR.MINOR.PATCH and refuses anything below v0.4.0. Do not change this
    # shape without bumping its MinimumFirmwareVersion.
    #   v0.5.0                  clean tree, HEAD is exactly a release tag
    #   v0.5.0+3.g77aed66       3 commits after that tag: every commit, i.e.
    #                           every improvement, gets its own version
    #   v0.5.0+3.g77aed66.dev   ... plus uncommitted changes
    #   0.0.0+77aed66           no tag reachable (shallow clone, tarball): the
    #                           build still works, but the monitor rejects it.
    #                           Push a tag - see "Releases and versioning".
    rev = run_git(["rev-parse", "--short", "HEAD"])
    # Only firmware tags: the app has its own app-vX.Y.Z sequence, and picking one
    # of those here would print "app-v0.6.0" as the firmware version.
    tag = run_git(["describe", "--tags", "--match", "v[0-9]*", "--abbrev=0"])

    if tag:
        version = tag
    else:
        version = "0.0.0+" + rev if rev else "0.0.0"

    if tag and rev:
        distance = run_git(["rev-list", "--count", tag + "..HEAD"])
        if distance and distance != "0":
            # Semver build metadata: stays comparable as tag's version, but
            # each commit shows up as a distinct build.
            version += "+" + distance + ".g" + rev

    if run_git(["status", "--porcelain", "--untracked-files=no"]):
        version += ".dev" if "+" in version else "+dev"

    return version

def get_firmware_specifier_build_flag():
    build_version = get_firmware_version()

    # The version is injected into a C string literal, so strip anything that
    # would break out of it (quotes, backslashes, spaces).
    build_version = re.sub(r"[^A-Za-z0-9._+-]", "-", build_version)

    build_flag = "-D __FW_VERSION__=\\\"" + build_version + "\\\""
    print ("Firmware Revision: " + build_version)
    if build_version.startswith("0.0.0"):
        print("  Warning: no git tag reachable from HEAD - XboxPostcodeMonitor needs >= v0.4.0.")
    return (build_flag)

def get_build_date_build_flag():
    # Date of the commit, not of the wall clock: rebuilding the same commit
    # (locally or in CI) produces the same firmware. Falls back to today when
    # git is unavailable.
    build_date = datetime.now(timezone.utc).strftime("%Y%m%d")
    commit_date = run_git(["show", "-s", "--format=%ct", "HEAD"])
    if commit_date:
        try:
            build_date = datetime.fromtimestamp(int(commit_date), timezone.utc).strftime("%Y%m%d")
        except ValueError:
            pass

    build_flag = "-D __BUILD_DATE__=" + build_date
    print("Build date: " + build_date + " (commit date, UTC)")
    return (build_flag)

env.Append(
    BUILD_FLAGS=[
        get_firmware_specifier_build_flag(),
        get_build_date_build_flag()
    ]
)

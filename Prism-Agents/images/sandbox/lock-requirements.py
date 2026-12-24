"""Makes requirements.txt from requirements.in: every distribution the pinned libraries need, at an exact version, with the SHA-256 of
its wheel for each architecture the image is built for (x86-64 and arm64), so that pip installs them with --require-hashes and nothing
else. Run it in the image's Python with network access, from this folder:

    docker run --rm -v "$PWD:/lock" -w /lock <python image> python -I lock-requirements.py

Wheels only (--only-binary=:all:): the image has no compiler, and nothing is built.
"""
import hashlib, os, re, subprocess, sys, tempfile

PLATFORMS = {'x86_64': 'manylinux_2_28_x86_64', 'aarch64': 'manylinux_2_28_aarch64'}
PYTHON = '%d.%d' % sys.version_info[:2]

def download(platform, folder):
    subprocess.run([sys.executable, '-m', 'pip', 'download', '--quiet', '--disable-pip-version-check', '--only-binary=:all:',
                    '--platform', platform, '--platform', 'manylinux2014_' + platform.split('_', 3)[-1], '--platform', 'any',
                    '--python-version', PYTHON, '--implementation', 'cp', '--dest', folder, '-r', 'requirements.in'], check=True)

def name_version(wheel):
    name, version = wheel.split('-')[:2]
    return re.sub(r'[-_.]+', '-', name).lower(), version

hashes = {}
for architecture, platform in PLATFORMS.items():
    with tempfile.TemporaryDirectory() as folder:
        download(platform, folder)
        for wheel in sorted(os.listdir(folder)):
            key = name_version(wheel)
            with open(os.path.join(folder, wheel), 'rb') as f:
                hashes.setdefault(key, set()).add(hashlib.sha256(f.read()).hexdigest())

lines = ['# Made by lock-requirements.py from requirements.in; do not edit. Python %s, wheels for %s.' % (PYTHON, ' and '.join(PLATFORMS))]
for (name, version), found in sorted(hashes.items()):
    lines.append('%s==%s \\' % (name, version))
    lines.extend('    --hash=sha256:%s%s' % (digest, ' \\' if i < len(found) - 1 else '') for i, digest in enumerate(sorted(found)))
with open('requirements.txt', 'w', newline='\n') as f:
    f.write('\n'.join(lines) + '\n')
print('\n'.join(lines))

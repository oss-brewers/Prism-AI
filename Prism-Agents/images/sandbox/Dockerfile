# The default sandbox image of Prism-Agents (WP-6.7; design 10, section 10; SBX-16): Python and Node.js for the container provider, on a base
# with no shell, no package manager, no compiler and no network tool. packages.md lists what it holds; build.ps1 sandbox-image builds it
# reproducibly (pinned bases, hashed wheels, SOURCE_DATE_EPOCH, rewritten timestamps) and records its digests in image.lock.json.
#
# What the provider needs of an image is its interpreters alone: the runner's client and interpreter, the idle process, the kernel check and
# the usage command all run through python or node, and users 65533 and 65534 need not have a name.

ARG PYTHON_IMAGE=python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7
ARG NODE_IMAGE=node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb
ARG RUNTIME_IMAGE=gcr.io/distroless/cc-debian13@sha256:d3060f1f46d2e4b2e11b5dfc1244df4402ec9f3e3cc2ecca5eae6bd1ee76890a

FROM ${NODE_IMAGE} AS node

FROM ${RUNTIME_IMAGE} AS runtime

FROM ${PYTHON_IMAGE} AS build
ENV PIP_NO_CACHE_DIR=1 PIP_DISABLE_PIP_VERSION_CHECK=1 PYTHONDONTWRITEBYTECODE=1
COPY requirements.txt /tmp/requirements.txt
# The libraries, from their wheels alone, each checked against its hash; then the package manager and what only a developer uses are removed,
# and the byte code is compiled with hashes, not times, so that two builds give the same files.
RUN python -m pip install --no-deps --require-hashes --only-binary=:all: --no-compile -r /tmp/requirements.txt \
 && python -m pip uninstall --yes pip \
 && cd /usr/local \
 && rm -rf bin/pip* bin/idle* bin/pydoc* bin/python*-config lib/python3.13/ensurepip lib/python3.13/idlelib lib/python3.13/tkinter \
      lib/python3.13/turtledemo lib/python3.13/test lib/python3.13/lib2to3 lib/python3.13/site-packages/setuptools* lib/python3.13/site-packages/wheel* \
      lib/python3.13/config-3.13-*-linux-gnu include share/man \
 && find /usr/local -depth -type d -name __pycache__ -exec rm -rf {} + \
 && find /usr/local/lib/python3.13/site-packages -depth -type d \( -name tests -o -name test \) -path '*/site-packages/*/*' -exec rm -rf {} + \
 && python -m compileall -q -j 0 --invalidation-mode unchecked-hash /usr/local/lib/python3.13
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=runtime / /runtime/
# The shared libraries the interpreters and the libraries' extensions load that the runtime base lacks, at their real paths (/lib and /usr/lib
# are one folder on this Debian), with the name they are loaded by beside each.
RUN set -eu; mkdir -p /staging; \
    find /usr/local/bin/python3.13 /usr/local/bin/node /usr/local/lib -type f \( -name '*.so*' -o -perm -u+x \) -print0 \
      | xargs -0 ldd 2>/dev/null | awk '/=> \// { print $3 } /^\t\/lib/ { print $1 }' | sort -u \
      | while read -r library; do \
          real=$(readlink -f "$library"); folder=$(dirname "$real"); name="$folder/$(basename "$library")"; \
          case "$real" in /usr/local/*) continue ;; esac; \
          if [ ! -e "/runtime$real" ] && [ ! -e "/staging$real" ]; then mkdir -p "/staging$folder"; cp "$real" "/staging$real"; fi; \
          if [ "$name" != "$real" ] && [ ! -e "/runtime$name" ] && [ ! -e "/staging$name" ]; then mkdir -p "/staging$folder"; ln -s "$(basename "$real")" "/staging$name"; fi; \
        done; \
    mkdir -p /staging/usr/local; cp -a /usr/local/bin /usr/local/lib /staging/usr/local/; \
    rm -f /staging/usr/local/bin/npm /staging/usr/local/bin/npx /staging/usr/local/bin/corepack; \
    find /staging -maxdepth 3 | sort | head -40

FROM ${RUNTIME_IMAGE}
COPY --from=build /staging/ /
ENV LANG=C.UTF-8 \
    PATH=/usr/local/bin:/usr/bin:/bin \
    PYTHONDONTWRITEBYTECODE=1 \
    MPLBACKEND=Agg \
    MPLCONFIGDIR=/tmp/matplotlib
USER 65534:65534
WORKDIR /tmp
LABEL org.opencontainers.image.title="prism-agents-sandbox" \
      org.opencontainers.image.description="The default sandbox image of Prism-Agents: Python and Node.js with data libraries, no shell, no package manager, no compiler, no network tool." \
      org.opencontainers.image.licenses="See packages.md" \
      org.opencontainers.image.source="Prism-Agents/images/sandbox"
CMD ["python", "-I", "-c", "import sys; print(sys.version)"]

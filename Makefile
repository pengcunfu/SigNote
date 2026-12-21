# ============================================================
#  SigNote - build / release entry point
#  Run `make` (or `make help`) for the target list.
#
#  KEEP THIS FILE PURE ASCII. GNU Make on Windows transcodes
#  non-ASCII text read from the makefile, so UTF-8 comments and
#  strings come out as mojibake in `make help`.
#  Check: LC_ALL=C grep -c '[^ -~	]' Makefile    # must be 0
# ============================================================

# --- Windows shell bootstrap (do not remove) -----------------------------
ifeq ($(OS),Windows_NT)
  sp       := $(subst ,, )
  GIT_ROOT := $(patsubst %/cmd,%,$(firstword $(filter %/cmd,$(subst ;, ,$(subst \,/,$(PATH))))))
  ifeq ($(wildcard $(GIT_ROOT)/usr/bin/sh.exe),)
    GIT_ROOT := $(firstword $(foreach d,C:/Program$(sp)Files/Git C:/Program$(sp)Files$(sp)(x86)/Git,\
                  $(if $(wildcard $(d)/usr/bin/sh.exe),$(d))))
  endif
  ifneq ($(GIT_ROOT),)
    PATH_SEP := $(if $(findstring ;,$(PATH)),;,:)
    SHELL    := $(GIT_ROOT)/usr/bin/sh.exe
    export PATH := $(GIT_ROOT)/usr/bin$(PATH_SEP)$(PATH)
  endif
endif

# ============================================================
#  CONFIG
# ============================================================
APP_ID      := SigNote
CSPROJ      := SigNote/SigNote.csproj
RUNTIME     := win-x64

PUBLISH_DIR := publish/$(RUNTIME)
RELEASE_DIR := publish/release
SERVER_RID  ?= linux-x64
SERVER_DIR  := publish/server/$(SERVER_RID)

VER := $(strip $(file <VERSION))

PS ?= $(if $(wildcard C:/Program$(sp)Files/PowerShell/7/pwsh.exe),pwsh,powershell)

CONFIG ?= Release
ARGS   ?=
BUMP_ARGS ?=

# Vite dev server used by `make run` (uncommon port, mirrors webui/vite.config.ts server.port)
VITE_PORT ?= 47321
DEV_URL   := http://localhost:$(VITE_PORT)

# ============================================================
.DEFAULT_GOAL := help

.PHONY: help build run server test publish publish-server package bump-version verify release clean webui

help:
	@echo "SigNote - available commands"
	@echo "$(if $(VER),  current version: $(VER),[warn] VERSION file missing)"
	@echo ""
	@echo "  make webui        Build the Vue single-page shell (webui/dist)"
	@echo "  make build        Build webui then the solution ($(CONFIG))"
	@echo "  make run          Start Vite dev server (npm run dev) and run the WPF host (Debug, dev mode)"
	@echo "  make server       Run the sync server (SigNote.Server, default http://localhost:5180)"
	@echo "  make test         Run the xunit suite (SigNote.Tests)"
	@echo "  make publish      Single-file publish -> $(PUBLISH_DIR)/"
	@echo "  make publish-server Self-contained single-file Linux server -> $(SERVER_DIR)/"
	@echo "  make package      Portable zip + updater exe + latest.json + NSIS installer -> $(RELEASE_DIR)/"
	@echo "  make bump-version Bump version only (VERSION + csproj; CHANGELOG written separately)"
	@echo "  make verify       Check VERSION / SigNote.csproj / CHANGELOG agree"
	@echo "  make release      verify, then tag v<VER> and push (starts the CI release)"
	@echo "  make clean        Remove build output"
	@echo ""
	@echo "  setup directory: $(RELEASE_DIR)"
	@echo "  make run ARGS=\"D:\\notes\\a.md\"   open a note at startup"
	@echo "  make server ARGS=\"--data D:\\sync-data\"   choose the server data directory"
	@echo "  make publish-server SERVER_RID=linux-arm64   choose the Linux server architecture"
	@echo "  make bump-version BUMP_ARGS=\"-Part minor\"   choose version bump (default: patch)"
	@echo "  CONFIG overrides the build configuration (default: Release)"

webui:
	@cd webui && { [ -d node_modules ] || npm install --no-audit --no-fund; } && npm run build

build: webui
	@dotnet build SigNote.slnx -c $(CONFIG) --nologo

# Fast dev loop: Vite dev server (HMR) + Debug WPF host pointed at it.
# No webui build / embedded assets needed; the host shows dev mode markers.
run:
	@cd webui && { [ -d node_modules ] || npm install --no-audit --no-fund; }
	@( cd webui && exec npm run dev -- --port $(VITE_PORT) --strictPort ) >/dev/null 2>&1 & \
	VITE_PID=$$!; \
	trap 'WINPID=$$(cat /proc/$$VITE_PID/winpid 2>/dev/null); \
	  if [ -n "$$WINPID" ]; then taskkill //F //T //PID $$WINPID >/dev/null 2>&1 || true; \
	  else kill $$VITE_PID 2>/dev/null || true; fi' EXIT INT TERM; \
	i=0; \
	until curl -fs -o /dev/null "$(DEV_URL)/"; do \
	  i=$$((i + 1)); \
	  if [ $$i -gt 60 ]; then echo "[error] vite dev server did not start on $(DEV_URL)"; exit 1; fi; \
	  sleep 0.5; \
	done; \
	echo "[dev] vite dev server ready: $(DEV_URL)"; \
	SIGNOTE_WEBUI_URL="$(DEV_URL)" dotnet run --project $(CSPROJ) -c Debug -p:SkipWebUiBuild=true -- $(ARGS)

server:
	@dotnet run --project SigNote.Server/SigNote.Server.csproj -c $(CONFIG) -- $(ARGS)

test:
	@dotnet test SigNote.Tests/SigNote.Tests.csproj -c $(CONFIG) --nologo

publish: webui
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/publish.ps1 $(ARGS)
	@echo "[ok] published -> $(PUBLISH_DIR)"

publish-server:
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/publish-server.ps1 -Runtime $(SERVER_RID) $(ARGS)
	@echo "[ok] published -> $(SERVER_DIR)/SigNote.Server"

package: webui
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/package-release.ps1 -OutputDir $(RELEASE_DIR) $(ARGS)
	@echo "[ok] release -> $(RELEASE_DIR)"

# Bump VERSION / csproj only. CHANGELOG.md is written separately before commit.
bump-version:
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/bump-version.ps1 $(BUMP_ARGS)

verify:
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/verify-version.ps1 $(ARGS)

# Outward-facing and hard to undo: pushes the tag that triggers release.yml.
# Refuses a dirty tree (an uncommitted version bump would tag the wrong
# commit) and refuses to reuse an existing tag.
release: verify
	@git diff --quiet && git diff --cached --quiet || { echo "[error] working tree is dirty - commit the version bump first"; exit 1; }
	@git rev-parse -q --verify "refs/tags/v$(VER)" >/dev/null && { echo "[error] tag v$(VER) already exists"; exit 1; } || true
	@git tag -a "v$(VER)" -m "$(APP_ID) v$(VER)"
	@echo "[ok] tagged v$(VER)"
	@git push origin "v$(VER)"
	@echo "[ok] pushed v$(VER) - GitHub Actions is now building the release"

clean:
	@rm -rf SigNote/bin SigNote/obj SigNote.Core/bin SigNote.Core/obj \
		SigNote.Server/bin SigNote.Server/obj SigNote.Tests/bin SigNote.Tests/obj \
		bin obj "$(PUBLISH_DIR)" server-data \
		SigNote-*.zip webui/dist
	@echo "[ok] cleaned build output"

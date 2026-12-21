# ============================================================
#  SuiLanNote - build / release entry point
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
APP_ID      := SuiLanNote
CSPROJ      := SuiLanNote/SuiLanNote.csproj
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

# ============================================================
.DEFAULT_GOAL := help

.PHONY: help build run server test publish publish-server package bump-version verify release clean webui

help:
	@echo "SuiLanNote - available commands"
	@echo "$(if $(VER),  current version: $(VER),[warn] VERSION file missing)"
	@echo ""
	@echo "  make webui        Build the Vue single-page shell (webui/dist)"
	@echo "  make build        Build webui then the solution ($(CONFIG))"
	@echo "  make run          Build and run the WPF host (Debug)"
	@echo "  make server       Run the sync server (SuiLanNote.Server, default http://localhost:5180)"
	@echo "  make test         Run the xunit suite (SuiLanNote.Tests)"
	@echo "  make publish      Single-file publish -> $(PUBLISH_DIR)/"
	@echo "  make publish-server Self-contained single-file Linux server -> $(SERVER_DIR)/"
	@echo "  make package      Portable zip + NSIS installer -> $(RELEASE_DIR)/"
	@echo "  make bump-version Bump version only (VERSION + csproj; CHANGELOG written separately)"
	@echo "  make verify       Check VERSION / SuiLanNote.csproj / CHANGELOG agree"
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
	@dotnet build SuiLanNote.slnx -c $(CONFIG) --nologo

run: webui
	@dotnet run --project $(CSPROJ) -c Debug -- $(ARGS)

server:
	@dotnet run --project SuiLanNote.Server/SuiLanNote.Server.csproj -c $(CONFIG) -- $(ARGS)

test:
	@dotnet test SuiLanNote.Tests/SuiLanNote.Tests.csproj -c $(CONFIG) --nologo

publish: webui
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/publish.ps1 $(ARGS)
	@echo "[ok] published -> $(PUBLISH_DIR)"

publish-server:
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/publish-server.ps1 -Runtime $(SERVER_RID) $(ARGS)
	@echo "[ok] published -> $(SERVER_DIR)/SuiLanNote.Server"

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
	@rm -rf SuiLanNote/bin SuiLanNote/obj SuiLanNote.Core/bin SuiLanNote.Core/obj \
		SuiLanNote.Server/bin SuiLanNote.Server/obj SuiLanNote.Tests/bin SuiLanNote.Tests/obj \
		bin obj "$(PUBLISH_DIR)" server-data \
		SuiLanNote-*.zip webui/dist
	@echo "[ok] cleaned build output"

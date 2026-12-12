APP = build/MouseChord.app
FLAGS = -swift-version 5 -O -target $(shell uname -m)-apple-macos13.0
CODE_SIGN_IDENTITY ?= -

.PHONY: build test
build: build/MouseChord.icns
	mkdir -p $(APP)/Contents/MacOS $(APP)/Contents/Resources
	cp build/MouseChord.icns $(APP)/Contents/Resources/
	cp Info.plist $(APP)/Contents/
	swiftc $(FLAGS) Sources/*.swift -o $(APP)/Contents/MacOS/MouseChord
	codesign --force --sign "$(CODE_SIGN_IDENTITY)" $(APP)
	codesign --verify --strict $(APP)

build/MouseChord.icns: Assets/MouseChord.png
	mkdir -p build/MouseChord.iconset
	set -e; for size in 16 32 128 256 512; do \
		base=build/MouseChord.iconset/icon_$${size}x$${size}; \
		sips -Z $$size $< --out $$base.png >/dev/null; \
		sips -Z $$((size * 2)) $< --out $$base@2x.png >/dev/null; \
	done
	iconutil -c icns build/MouseChord.iconset -o $@

test:
	mkdir -p build
	swiftc $(FLAGS) $(filter-out Sources/App.swift Sources/Settings.swift,$(wildcard Sources/*.swift)) Tests/*.swift -o build/check
	build/check

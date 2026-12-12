APP = build/MouseChord.app
FLAGS = -swift-version 5 -O -target $(shell uname -m)-apple-macos13.0

.PHONY: build test
build:
	mkdir -p $(APP)/Contents/MacOS
	cp Info.plist $(APP)/Contents/
	swiftc $(FLAGS) Sources/*.swift -o $(APP)/Contents/MacOS/MouseChord
	codesign --force --sign - $(APP)
	codesign --verify --strict $(APP)

test:
	mkdir -p build
	swiftc $(FLAGS) Sources/Core.swift Sources/Events.swift Tests/*.swift -o build/check
	build/check

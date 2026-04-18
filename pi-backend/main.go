package main

import (
	"bufio"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"math"
	"os"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/omakoto/raspberry-switch-control/nscontroller"
)

const (
	defaultDevicePath  = "/dev/hidg0"
	defaultTickInterval = 5 * time.Millisecond
)

type stickPosition struct {
	X float64 `json:"x"`
	Y float64 `json:"y"`
}

type controllerState struct {
	PressedButtons []string      `json:"pressedButtons"`
	DPad           string        `json:"dPad"`
	LeftStick      stickPosition `json:"leftStick"`
	RightStick     stickPosition `json:"rightStick"`
}

type backendCommand struct {
	CommandID int64           `json:"commandId"`
	Type      string          `json:"type"`
	State     controllerState `json:"state"`
}

type statusEvent struct {
	EventType              string `json:"eventType"`
	IsReady                bool   `json:"isReady"`
	IsControllerEnumerated bool   `json:"isControllerEnumerated"`
	LastError              string `json:"lastError,omitempty"`
}

type commandResultEvent struct {
	EventType string `json:"eventType"`
	CommandID int64  `json:"commandId"`
	Success   bool   `json:"success"`
	Error     string `json:"error,omitempty"`
}

type backend struct {
	mu          sync.Mutex
	devicePath  string
	tickInterval time.Duration
	controller  *nscontroller.Controller
	current     controllerState
	lastError   string
	eventWriter io.Writer
}

func main() {
	eventWriter, err := reserveJSONStdout()
	if err != nil {
		log.Fatalf("failed to reserve stdout for JSON events: %v", err)
	}

	log.SetOutput(os.Stderr)
	log.SetFlags(log.LstdFlags | log.Lmicroseconds)

	be := &backend{
		devicePath:   defaultDevicePath,
		tickInterval: defaultTickInterval,
		current:      neutralState(),
		eventWriter:  eventWriter,
	}

	if err := be.emitStatus(); err != nil {
		log.Fatalf("failed to emit initial status: %v", err)
	}

	scanner := bufio.NewScanner(os.Stdin)
	for scanner.Scan() {
		var command backendCommand
		if err := json.Unmarshal(scanner.Bytes(), &command); err != nil {
			be.setError(err)
			_ = be.emitStatus()
			continue
		}

		if err := be.handleCommand(command); err != nil {
			if errors.Is(err, io.EOF) {
				return
			}

			be.setError(err)
		}

		success, errText := be.commandOutcome()
		if err := be.emitCommandResult(command.CommandID, success, errText); err != nil {
			log.Printf("failed to emit command result: %v", err)
			os.Exit(1)
		}

		if err := be.emitStatus(); err != nil {
			log.Printf("failed to emit status: %v", err)
			os.Exit(1)
		}

		if command.Type == "shutdown" {
			return
		}
	}

	if err := scanner.Err(); err != nil {
		be.setError(err)
		_ = be.emitStatus()
		os.Exit(1)
	}
}

func (b *backend) handleCommand(command backendCommand) error {
	switch command.Type {
	case "initialize":
		return b.initialize(command.State)
	case "applyState":
		return b.applyState(command.State)
	case "resetToNeutral":
		return b.resetToNeutral()
	case "shutdown":
		return b.shutdown()
	default:
		return fmt.Errorf("unknown command %q", command.Type)
	}
}

func (b *backend) initialize(initial controllerState) error {
	b.mu.Lock()
	defer b.mu.Unlock()

	if err := b.ensureControllerLocked(); err != nil {
		return err
	}

	return b.applyStateLocked(initial)
}

func (b *backend) applyState(state controllerState) error {
	b.mu.Lock()
	defer b.mu.Unlock()

	if err := b.ensureControllerLocked(); err != nil {
		return err
	}

	return b.applyStateLocked(state)
}

func (b *backend) resetToNeutral() error {
	b.mu.Lock()
	defer b.mu.Unlock()

	if b.controller == nil {
		b.current = neutralState()
		b.clearErrorLocked()
		return nil
	}

	return b.applyStateLocked(neutralState())
}

func (b *backend) shutdown() error {
	b.mu.Lock()
	defer b.mu.Unlock()

	if b.controller != nil {
		if err := b.mapStateLocked(neutralState()); err != nil {
			return err
		}

		b.controller.Send()
		b.controller.Close()
		b.controller = nil
	}

	b.current = neutralState()
	b.clearErrorLocked()
	return nil
}

func (b *backend) ensureControllerLocked() error {
	if b.controller != nil {
		return nil
	}

	controller := nscontroller.NewController(b.devicePath, b.tickInterval)
	controller.LogLevel = 0
	if err := controller.Connect(); err != nil {
		return fmt.Errorf("connect controller on %s: %w", b.devicePath, err)
	}

	b.controller = controller
	return nil
}

func (b *backend) applyStateLocked(state controllerState) error {
	if err := b.mapStateLocked(state); err != nil {
		return err
	}

	b.controller.Send()
	b.current = state.normalize()
	b.clearErrorLocked()
	return nil
}

func (b *backend) mapStateLocked(state controllerState) error {
	if b.controller == nil {
		return errors.New("controller is not initialized")
	}

	normalized := state.normalize()
	input := &b.controller.Input

	input.Dpad.Up = 0
	input.Dpad.Down = 0
	input.Dpad.Left = 0
	input.Dpad.Right = 0

	input.Button.A = 0
	input.Button.B = 0
	input.Button.X = 0
	input.Button.Y = 0
	input.Button.L = 0
	input.Button.R = 0
	input.Button.ZL = 0
	input.Button.ZR = 0
	input.Button.Home = 0
	input.Button.Plus = 0
	input.Button.Minus = 0
	input.Button.Capture = 0

	input.Stick.Left.Press = 0
	input.Stick.Right.Press = 0
	input.Stick.Left.X = clampAxis(normalized.LeftStick.X)
	input.Stick.Left.Y = invertAxis(normalized.LeftStick.Y)
	input.Stick.Right.X = clampAxis(normalized.RightStick.X)
	input.Stick.Right.Y = invertAxis(normalized.RightStick.Y)

	switch normalizeName(normalized.DPad) {
	case "", "neutral":
	case "up":
		input.Dpad.Up = 1
	case "upright":
		input.Dpad.Up = 1
		input.Dpad.Right = 1
	case "right":
		input.Dpad.Right = 1
	case "downright":
		input.Dpad.Down = 1
		input.Dpad.Right = 1
	case "down":
		input.Dpad.Down = 1
	case "downleft":
		input.Dpad.Down = 1
		input.Dpad.Left = 1
	case "left":
		input.Dpad.Left = 1
	case "upleft":
		input.Dpad.Up = 1
		input.Dpad.Left = 1
	default:
		return fmt.Errorf("unsupported dPad value %q", normalized.DPad)
	}

	for _, button := range normalized.PressedButtons {
		switch normalizeName(button) {
		case "a":
			input.Button.A = 1
		case "b":
			input.Button.B = 1
		case "x":
			input.Button.X = 1
		case "y":
			input.Button.Y = 1
		case "plus":
			input.Button.Plus = 1
		case "minus":
			input.Button.Minus = 1
		case "home":
			input.Button.Home = 1
		case "capture":
			input.Button.Capture = 1
		case "l":
			input.Button.L = 1
		case "r":
			input.Button.R = 1
		case "zl":
			input.Button.ZL = 1
		case "zr":
			input.Button.ZR = 1
		case "leftstick":
			input.Stick.Left.Press = 1
		case "rightstick":
			input.Stick.Right.Press = 1
		default:
			return fmt.Errorf("unsupported button %q", button)
		}
	}

	return nil
}

func (b *backend) emitStatus() error {
	b.mu.Lock()
	event := statusEvent{
		EventType:              "status",
		IsReady:                b.controller != nil && b.lastError == "",
		IsControllerEnumerated: b.controller != nil && b.lastError == "",
		LastError:              b.lastError,
	}
	b.mu.Unlock()

	return json.NewEncoder(b.eventWriter).Encode(event)
}

func (b *backend) emitCommandResult(commandID int64, success bool, errText string) error {
	event := commandResultEvent{
		EventType: "commandResult",
		CommandID: commandID,
		Success:   success,
		Error:     errText,
	}

	return json.NewEncoder(b.eventWriter).Encode(event)
}

func (b *backend) commandOutcome() (bool, string) {
	b.mu.Lock()
	defer b.mu.Unlock()
	return b.lastError == "", b.lastError
}

func (b *backend) setError(err error) {
	b.mu.Lock()
	defer b.mu.Unlock()
	b.lastError = err.Error()
}

func (b *backend) clearErrorLocked() {
	b.lastError = ""
}

func neutralState() controllerState {
	return controllerState{
		PressedButtons: []string{},
		DPad:           "neutral",
		LeftStick:      stickPosition{},
		RightStick:     stickPosition{},
	}
}

func (s controllerState) normalize() controllerState {
	state := controllerState{
		PressedButtons: make([]string, 0, len(s.PressedButtons)),
		DPad:           s.DPad,
		LeftStick: stickPosition{
			X: clampAxis(s.LeftStick.X),
			Y: clampAxis(s.LeftStick.Y),
		},
		RightStick: stickPosition{
			X: clampAxis(s.RightStick.X),
			Y: clampAxis(s.RightStick.Y),
		},
	}

	seen := make(map[string]struct{}, len(s.PressedButtons))
	for _, button := range s.PressedButtons {
		if _, exists := seen[button]; exists {
			continue
		}

		seen[button] = struct{}{}
		state.PressedButtons = append(state.PressedButtons, button)
	}

	return state
}

func clampAxis(value float64) float64 {
	return math.Max(-1, math.Min(1, value))
}

func invertAxis(value float64) float64 {
	return -clampAxis(value)
}

func reserveJSONStdout() (*os.File, error) {
	dupFD, err := syscall.Dup(int(os.Stdout.Fd()))
	if err != nil {
		return nil, err
	}

	writer := os.NewFile(uintptr(dupFD), "json-stdout")
	os.Stdout = os.Stderr
	return writer, nil
}

func normalizeName(value string) string {
	return strings.ToLower(strings.ReplaceAll(strings.ReplaceAll(strings.TrimSpace(value), "-", ""), "_", ""))
}

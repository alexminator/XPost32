#pragma once

#include <atomic>

#include <Arduino.h>
#include <Wire.h>
#include "codes.h"
#include "display.h"
#include "platform.h"

/* DISPLAY */
#define SSD1306_DISP_ADDRESS 0x3C

/* MAX6958 emulation */
#define MAX6958_ADDRESS 0x38
#define MAX6958_REGISTER_SIZE 0x25

/* POST Code storage */
#define POST_MAX_QUEUE_SIZE 30

#define CTRL_C 3

// State machine states
enum State {
    STATE_RETURN_TO_REPL,
    STATE_REPL,
    STATE_POST_MONITOR,
    STATE_LAST_CODES,
    STATE_TOGGLE_TIMESTAMP,
    STATE_TOGGLE_COLORS,
    STATE_DISPLAY_MIRROR,
    STATE_DISPLAY_ROTATE,
    STATE_CONFIG_SHOW,
    STATE_CONFIG_SAVE,
    STATE_PRINT_VERSION,
    STATE_PRINT_HELP,
    STATE_BOOTSEL,
    STATE_SET_I2C0_PINS,
};

// For communication from the Arduino loop task to the receiver task
enum CrossThreadMsg: uint32_t {
    INVALID = 0,
    RESET_TIMESTAMP = 1,
    SET_I2C0_PINS = 2, // low byte = this code, byte 1 = SDA pin, byte 2 = SCL pin
};

static inline uint32_t packSetI2C0PinsMsg(uint8_t sda, uint8_t scl) {
    return (uint32_t)SET_I2C0_PINS | ((uint32_t)sda << 8) | ((uint32_t)scl << 16);
}

enum MAX6958Registers {
    NoOp = 0x00,
    DecodeMode = 0x01,
    Intensity = 0x02,
    ScanLimit = 0x03,
    Configuration = 0x04,
    FactoryReserved = 0x05,
    GpIo = 0x06,
    DisplayTest = 0x07,
    ReadKeyDebounced = 0x08,
    ReadKeyPressed = 0x0C,
    Digit0 = 0x20,
    Digit1 = 0x21,
    Digit2 = 0x22,
    Digit3 = 0x23,
    Segments = 0x24,
};

class RuntimeState {
public:
    RuntimeState(Display &display);

    // Probes the bus and initialises the display.
    bool begin();

    inline void setCurrentState(State state) { currentState = state; }
    inline State getCurrentState() { return currentState; }

    // The bus is shared with whatever drives the MAX6958 emulation, so a
    // register index outside the datasheet map must never reach the array.
    inline void setRegister(uint8_t reg, uint8_t value) {
        if (reg < MAX6958_REGISTER_SIZE) {
            registers[reg] = value;
        }
    }
    inline uint8_t getRegister(uint8_t reg) {
        return reg < MAX6958_REGISTER_SIZE ? registers[reg] : 0;
    }

    inline void resetTimestamp() { prevPrintedTimestamp = 0; }
    inline uint64_t nextPrintedTimestampDelta(uint64_t ts) {
        uint64_t result = prevPrintedTimestamp == 0 ? 0 : ts - prevPrintedTimestamp;
        prevPrintedTimestamp = ts;
        return result;
    }

    inline Display *display() { return &_display; }

    inline uint8_t getXboxSdaPin() { return xboxSdaPin; }
    inline uint8_t getXboxSclPin() { return xboxSclPin; }
    inline void setXboxI2CPins(uint8_t sda, uint8_t scl) { xboxSdaPin = sda; xboxSclPin = scl; }

    inline bool isPostCodeQueueFull() { return _postCodeQueue.isFull(); }
    inline bool isPostCodeQueueEmpty() { return _postCodeQueue.isEmpty(); }

    inline bool popPostCode(SegmentData *segDataOut) { return _postCodeQueue.pop(segDataOut); }
    // Consumer side only: _tail is owned by the loop task.
    inline void clearPostCodeQueue() { _postCodeQueue.clear(); }

    // Codes dropped because the consumer (serial log + display) fell behind.
    inline uint16_t takeDroppedCodeCount() { return _postCodeQueue.takeDroppedCount(); }

    inline uint32_t getTotalDroppedCodeCount() const { return _postCodeQueue.totalDropped(); }

    // Digits can arrive in their own I2C transactions, so the partially
    // assembled code word has to outlive a single onReceive callback.
    inline void addDigitCode(uint8_t digitIndex, uint8_t value) {
        if (digitIndex < POST_CODE_WORD_COUNT) {
            pendingCodeWord |= (uint16_t)(value & 0x0F) << (4 * digitIndex);
        }
    }

    inline void commitSegmentCode(uint8_t segmentByte) {
        setSegmentCode(segmentByte, pendingCodeWord);
        pendingCodeWord = 0;
    }

    // Producer-side reset, used when monitoring restarts so a half-assembled
    // code from the previous session can't bleed into the first new one.
    inline void resetCodeAccumulator() {
        resetCodeWords();
        currSegment = SegmentByte(0);
    }

    inline void setSegmentCode(uint8_t segmentByte, uint16_t codeWord) {
        SegmentByte seg(segmentByte);
        uint8_t rawIndex = seg.index();

        if (rawIndex == 0) {
            // Blank write: no digit data, but the console sends it between
            // every part of a genuine multi-part code tagged with that code's flavor.
            if (currSegment.index() != 0 && seg.flavor() == currSegment.flavor()) {
                sawContinuationMarker = true;
            }
            return;
        }

        uint8_t code_idx = 0;
        switch (rawIndex) {
            case 1:
                code_idx = 0;
                break;
            case 2:
                code_idx = 1;
                break;
            case 4:
                code_idx = 2;
                break;
            case 8:
                code_idx = 3;
                break;
            default:
                return;
        }

        bool isContinuation = currSegment.index() != 0
            && sawContinuationMarker
            && seg.flavor() == currSegment.flavor();

        if (currSegment.index() != 0 && !isContinuation) {
            // Pending accumulation was never continued (no matching blank
            // marker seen); flush it standalone instead of merging stale
            // data into this segment.
            enqueueCode();
        }

        codeWords[code_idx] = codeWord;
        currSegment = seg;
        sawContinuationMarker = false;

        if (rawIndex == 1) {
            enqueueCode();
        }
    }

    inline void enqueueCode() {
        SegmentData segData = {
            .code = assembleCode(codeWords),
            .flavor = currSegment.flavor(),
            .timestamp = now_us64(),
        };
        _postCodeQueue.push(segData);
        putCodeCache(segData.flavor, segData.code);
        resetCodeWords();
        currSegment = SegmentByte(0);
    }

    inline uint64_t getCachedCode(CodeIndex index) {
        if (index >= CODE_IDX_MAX) {
            return 0;
        }

        return codeCache[index].load(std::memory_order_acquire);
    }
private:
    // Single-producer (Wire receive callback) / single-consumer (loop) ring
    // buffer. The producer runs in the I2C driver task and the consumer in the
    // Arduino loop task, so the counters have to be atomic; a generic queue
    // class with plain in/out indices can lose an entry when both sides race.
    class PostCodeQueue {
    public:
        bool push(const SegmentData &item) {
            const uint16_t head = _head.load(std::memory_order_relaxed);
            const uint16_t next = (uint16_t)((head + 1) % CAPACITY);
            if (next == _tail.load(std::memory_order_acquire)) {
                _dropped.fetch_add(1, std::memory_order_relaxed);
                _totalDropped.fetch_add(1, std::memory_order_relaxed);
                return false;
            }
            _items[head] = item;
            _head.store(next, std::memory_order_release);
            return true;
        }

        bool pop(SegmentData *out) {
            const uint16_t tail = _tail.load(std::memory_order_relaxed);
            if (tail == _head.load(std::memory_order_acquire)) {
                return false;
            }
            *out = _items[tail];
            _tail.store((uint16_t)((tail + 1) % CAPACITY), std::memory_order_release);
            return true;
        }

        bool isEmpty() const { return _head.load(std::memory_order_acquire) == _tail.load(std::memory_order_acquire); }
        bool isFull() const {
            const uint16_t next = (uint16_t)((_head.load(std::memory_order_acquire) + 1) % CAPACITY);
            return next == _tail.load(std::memory_order_acquire);
        }

        // Consumer-side reset: drop whatever is still queued.
        void clear() { _tail.store(_head.load(std::memory_order_acquire), std::memory_order_release); }

        uint16_t takeDroppedCount() {
            return _dropped.exchange(0, std::memory_order_relaxed);
        }

        // Cumulative counter: takeDroppedCount() resets its own copy, so a
        // session that already printed the warning had no way to be audited
        // afterwards (the app's '@queue dropped=N' query reads this one).
        uint32_t totalDropped() const {
            return _totalDropped.load(std::memory_order_relaxed);
        }

    private:
        // One slot stays empty so full and empty are distinguishable.
        static constexpr uint16_t CAPACITY = POST_MAX_QUEUE_SIZE + 1;
        SegmentData _items[CAPACITY] = {};
        std::atomic<uint16_t> _head{0};
        std::atomic<uint16_t> _tail{0};
        std::atomic<uint16_t> _dropped{0};
        std::atomic<uint32_t> _totalDropped{0};
    };

    uint64_t prevPrintedTimestamp = 0;

    SegmentByte currSegment = SegmentByte(0);

    uint16_t pendingCodeWord = 0;
    uint16_t codeWords[POST_CODE_WORD_COUNT] = {0};
    // Set when an index-0 (blank) Segments write of the same flavor as
    // currSegment is observed; consumed by the next real segment to prove
    // it's a genuine continuation rather than an unrelated/abandoned one.
    bool sawContinuationMarker = false;
    // Written by the receive callback, read by the REPL's "last codes".
    std::atomic<uint64_t> codeCache[CODE_IDX_MAX] = {};

    State currentState = STATE_POST_MONITOR;
    uint8_t registers[MAX6958_REGISTER_SIZE] = {0};
    uint8_t xboxSdaPin = PIN_SDA_XBOX;
    uint8_t xboxSclPin = PIN_SCL_XBOX;

        Display  &_display;
    PostCodeQueue _postCodeQueue;

    inline bool putCodeCache(CodeFlavor flavor, uint64_t code) {
        uint8_t index = getCodeIndexForFlavor(flavor);
        if (index == CODE_IDX_INVALID) {
            return false;
        }
        codeCache[index].store(code, std::memory_order_release);
        return true;
    }

    inline void resetCodeWords() {
        codeWords[0] = 0;
        codeWords[1] = 0;
        codeWords[2] = 0;
        codeWords[3] = 0;
        pendingCodeWord = 0;
        sawContinuationMarker = false;
    }
};
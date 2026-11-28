#pragma once

#include <Wire.h>
#include <U8g2lib.h>
#include <soc/soc_caps.h>

// Targets with a single I2C controller (ESP32-C3) use it for the Xbox bus as a
// slave, so there is no Wire1 and u8g2's 2ND_HW_I2C HAL can't be used: the OLED
// is bit-banged instead.
#if SOC_I2C_NUM >= 2
#define DISPLAY_USES_SW_I2C 0
#else
#define DISPLAY_USES_SW_I2C 1
#endif

#define CODEBUF_SZ 18

enum DisplayRotation {
    DISPLAY_LANDSCAPE = 0,
    DISPLAY_PORTRAIT = 1,
};

static inline const u8g2_cb_t *getInternalRotation(DisplayRotation rotation, bool mirrored) {
    if (rotation == DISPLAY_LANDSCAPE) {
        return mirrored ? U8G2_R2 : U8G2_R0;
    } else if (rotation == DISPLAY_PORTRAIT) {
        return mirrored ? U8G2_R3 : U8G2_R1;
    }

    return U8G2_R0;
}

class Display {
public:
    // The U8G2 instance is owned by the caller and referenced, never copied:
    // a by-value copy would duplicate the framebuffer and leave u8g2's
    // internal pointers aimed at the original object.
    Display(uint8_t i2cAddress, uint8_t sdaPin, uint8_t sclPin, U8G2 &displayInstance)
        : address(i2cAddress), _sdaPin(sdaPin), _sclPin(sclPin), display(displayInstance)
    {}

    // Owns a framebuffer reference and driver state; copying it would share
    // that state between two independent displays.
    Display(const Display &) = delete;
    Display &operator=(const Display &) = delete;

    bool begin();

    bool isDisplayLandscape() {
        return (currentRotation == DISPLAY_LANDSCAPE);
    }

    bool isDisplayPortrait() {
        return (currentRotation == DISPLAY_PORTRAIT);
    }

    void setRotation(DisplayRotation rotation) {
        if (!initialized) {
            return;
        }

        display.setDisplayRotation(getInternalRotation(rotation, mirrored));
        display.clearBuffer();
        cursorY = 0;

        currentRotation = rotation;
    }

    void toggleRotation() {
        setRotation(
            isDisplayLandscape()
            ? DISPLAY_PORTRAIT
            : DISPLAY_LANDSCAPE
        );
    }

    void setMirroring(bool mirrorDisplay) {
        mirrored = mirrorDisplay;
        setRotation(currentRotation);
    }

    void toggleMirroring() {
        setMirroring(!mirrored);
    }

    void clear() {
        if (!initialized) {
            return;
        }

        display.clearBuffer();
        cursorY = 0;
    }

    void printMessage(const char *header, const char *text, int durationMs = 1000);
    void printCenteredH(const char *text, int16_t y);
    void printCode(uint64_t code, const char *flavor);
private:
    uint8_t address;
    uint8_t _sdaPin;
    uint8_t _sclPin;
    DisplayRotation currentRotation = DISPLAY_LANDSCAPE;
    U8G2 &display;
    bool mirrored = false;
    bool initialized = false;
    int16_t cursorY = 0;
    // Up to 16 hex digits (uint64_t) + NUL
    char codeBuf[CODEBUF_SZ] = {0};
};

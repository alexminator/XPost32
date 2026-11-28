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

// NACKs seen on the bit-banged display bus. Lets the boot log tell a missing
// panel apart from one that answers the probe but rejects the frames.
#if DISPLAY_USES_SW_I2C
uint32_t displaySwI2cNackCount();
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
        : address(i2cAddress), _sdaPin(sdaPin), _sclPin(sclPin), display(&displayInstance)
    {}

    // Owns a framebuffer reference and driver state; copying it would share
    // that state between two independent displays.
    Display(const Display &) = delete;
    Display &operator=(const Display &) = delete;

    // Initialises the u8g2 setup the caller constructed it with (128x64 SSD1306).
    bool begin();

    // Address that actually answered the probe. SSD1306 modules ship with the
    // SA0 strap in either position, so this can differ from the address the
    // Display was constructed with.
    uint8_t getAddress() const { return address; }

    uint8_t getDisplayWidth() const { return display->getDisplayWidth(); }
    uint8_t getDisplayHeight() const { return display->getDisplayHeight(); }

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

        display->setDisplayRotation(getInternalRotation(rotation, mirrored));
        display->clearBuffer();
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

        display->clearBuffer();
        cursorY = 0;
    }

    void printMessage(const char *header, const char *text, int durationMs = 1000);
    // Two-colour 0.96" panels light their top rows yellow and the rest blue.
    // The boot layout uses that split: labels go in the band, the large text
    // stays in the blue area below it.
    static constexpr uint8_t YELLOW_BAND_ROWS = 16;

    // FW banner: "FW" inside the yellow band, version and build date each on
    // their own line in the blue area.
    // Boot screens wait after drawing so their text can be read. Those waits can
    // be pre-empted by the hook (returning true ends the wait early), which lets a
    // monitor app that connects mid-boot be answered instead of waiting ~10 s.
    void setBootWaitHook(bool (*hook)());

    void printFwBanner(const char *version, const char *date, int durationMs = 2000);

    // Boot credits: a title alone in the blue area (band left black), then a
    // band label followed by the author sliding in from the right.
    void printBootTitle(const char *title, int durationMs = 2500);
    void printBootAuthor(const char *bandText, const char *author, int durationMs = 3000);
    // Band label plus one line centred in the blue area, used for the clone
    // notice. The line drops to the narrow font when it would not fit.
    void printBootLines(const char *bandText, const char *text, int durationMs = 2500);
    // Band label plus three steps in the blue area, shown while the desktop
    // monitor app is attached and the console has not sent a code yet. It
    // replaces the idle logo so the panel says what is still missing.
    void printAppGuide(const char *bandText, const char *line1, const char *line2,
                       const char *line3, int durationMs = 0);
    // Marquee for the yellow band: draws `text` at horizontal offset `x` with
    // the band cleared first (the idle logo in the blue area is left alone) and
    // pushes only the band rows. Reports the text width so the caller knows when
    // it has scrolled fully out.
    int16_t bandTextWidth(const char *text);
    void drawBandMarquee(const char *text, int16_t x);
    // Compositing for the idle animation: drawXbm() places one XBM bitmap
    // (1 = pixel on) without sending it, flush() pushes the frame out. Without
    // the split every animation frame would cost two full panel refreshes.
    void drawXbm(int16_t x, int16_t y, uint8_t width, uint8_t height, const uint8_t *bitmap);
    void flush();
    // Pushes the framebuffer to the panel, transferring only the pages and
    // columns that changed since the last push (diffed against a shadow copy).
    // A full 128x64 transfer costs ~110 ms on the bit-banged C3 bus and most
    // frames repaint large areas identically, so this is what keeps the panel
    // responsive. Use it instead of u8g2's sendBuffer() everywhere.
    void push();
    void printCenteredH(const char *text, int16_t y);
    void printCode(uint64_t code, const char *flavor);
private:
    // One frame of the author slide: band label plus the title at authorX.
    void drawBootAuthorFrame(const char *bandText, const char *author, int16_t authorX);

    uint8_t address;
    uint8_t _sdaPin;
    uint8_t _sclPin;
    DisplayRotation currentRotation = DISPLAY_LANDSCAPE;
    U8G2 *display;
    bool mirrored = false;
    bool initialized = false;
    int16_t cursorY = 0;
    // What the panel is currently showing, for the dirty-region diff in push().
    // Invalid until the first push, which then sends everything.
    static constexpr uint16_t PANEL_SHADOW_BYTES = 128 * 64 / 8;
    uint8_t panelShadow[PANEL_SHADOW_BYTES] = {0};
    bool panelShadowValid = false;
    // Up to 16 hex digits (uint64_t) + NUL
    char codeBuf[CODEBUF_SZ] = {0};
};

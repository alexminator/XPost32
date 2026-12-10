#include "display.h"

#include <driver/gpio.h>

#define FONT_SMALL u8g2_font_6x10_tf
#define FONT_TINY u8g2_font_4x6_tf
#define FONT_LARGE u8g2_font_profont22_tr

#define DISPLAY_I2C_CLOCK 400000UL

namespace {
// Optional pre-emption for the waits that keep a boot screen on the panel: when
// the hook reports that somebody is already talking on the port the wait ends
// early, so a monitor app does not have to sit through the whole boot.
bool (*bootWaitHook)() = nullptr;

// True when a host is already talking on the port. Goes through the hook so the
// pre-emption flag is set by the same code the waits use.
bool bootInterruptedNow() {
    return bootWaitHook != nullptr && bootWaitHook();
}

void waitMs(uint16_t ms) {
    if (bootWaitHook == nullptr) {
        delay(ms);
        return;
    }

    // 1 ms steps: the monitor app reads the port without waiting for a reply, so
    // a boot wait that only looks every few milliseconds still loses the race.
    const uint32_t start = millis();
    while ((uint32_t)(millis() - start) < ms) {
        if (bootWaitHook()) {
            return;
        }
        delay(1);
    }
}
} // namespace

void Display::setBootWaitHook(bool (*hook)()) {
    bootWaitHook = hook;
}

#if DISPLAY_USES_SW_I2C
namespace {
// Minimal bit-banged I2C master, only used to check whether an OLED answers
// its address. u8g2 drives the bus itself once begin() returns true; on these
// targets the single I2C peripheral is already taken by the Xbox slave bus, so
// there is no Wire instance left to probe with.
// Half period of the bit-banged clock, chosen by measuring a full 128x64
// refresh: 10 us took ~470 ms (under 2 fps, what made the animation crawl),
// 5 us ~218 ms, 3 us ~165 ms and this value ~113 ms (~9 fps), measured over the
// boot sequence with zero NACKs on the 0.96" modules tested. Shorter than this
// the loop overhead alone sets the clock and the bus climbs past the
// SSD1306's 100 kHz rating, so this is the practical floor.
constexpr uint8_t BITBANG_DELAY_US = 1;

void bbDelay() { delayMicroseconds(BITBANG_DELAY_US); }

// gpio_set_level() instead of digitalWrite(): Arduino's version costs a few
// microseconds of bookkeeping per call, and with two level changes per bit
// that overhead was most of the bit period.
inline void bbWrite(uint8_t pin, bool level) {
    gpio_set_level((gpio_num_t)pin, level ? 1 : 0);
}

// SDA must only change while SCL is low, so the slave sees stable data.
void bbWriteBit(uint8_t sdaPin, uint8_t sclPin, bool level) {
    bbWrite(sdaPin, level);
    bbDelay();
    bbWrite(sclPin, true);
    bbDelay();
    bbWrite(sclPin, false);
    // No third delay: the next bit's setup delay is this bit's low period.
}

bool bbWriteByte(uint8_t sdaPin, uint8_t sclPin, uint8_t value) {
    for (int8_t bit = 7; bit >= 0; bit--) {
        bbWriteBit(sdaPin, sclPin, (value >> bit) & 0x01);
    }

    // ACK slot: release SDA and let the slave pull it low. Switch to
    // INPUT_PULLUP before reading: OUTPUT_OPEN_DRAIN leaves the input path
    // disabled on ESP32, so digitalRead() would always report 0 and a missing
    // OLED would look like an ACK (and then every message would bit-bang a
    // full framebuffer at a device that is not there).
    pinMode(sdaPin, INPUT_PULLUP);
    bbDelay();
    bbWrite(sclPin, true);
    bbDelay();
    const bool ack = digitalRead(sdaPin) == LOW;
    bbWrite(sclPin, false);
    bbDelay();
    pinMode(sdaPin, OUTPUT_OPEN_DRAIN);
    bbWrite(sdaPin, true);
    bbDelay();
    return ack;
}

// The lines are open-drain: HIGH only releases the pin and relies on the
// display module's pull-ups, so a missing display reads as "no ACK".
bool probeI2cAddress(uint8_t sdaPin, uint8_t sclPin, uint8_t i2cAddress) {
    pinMode(sdaPin, OUTPUT_OPEN_DRAIN);
    pinMode(sclPin, OUTPUT_OPEN_DRAIN);
    bbWrite(sdaPin, true);
    bbWrite(sclPin, true);
    bbDelay();

    // START: SDA falls while SCL is high.
    bbWrite(sdaPin, false);
    bbDelay();
    bbWrite(sclPin, false);
    bbDelay();

    const bool ack = bbWriteByte(sdaPin, sclPin, (uint8_t)(i2cAddress << 1));

    // STOP: SDA rises while SCL is high.
    bbWrite(sdaPin, false);
    bbDelay();
    bbWrite(sclPin, true);
    bbDelay();
    bbWrite(sdaPin, true);
    bbDelay();

    return ack;
}

// A slave interrupted mid-transfer keeps driving SDA low, which makes every
// following probe read as "no ACK". Nine clocks plus a STOP is the standard
// I2C bus recovery that lets it let go of the line.
void bbRecoverBus(uint8_t sdaPin, uint8_t sclPin) {
    pinMode(sdaPin, INPUT_PULLUP);
    pinMode(sclPin, OUTPUT_OPEN_DRAIN);
    bbWrite(sclPin, true);
    bbDelay();

    for (uint8_t i = 0; i < 9; i++) {
        bbWrite(sclPin, false);
        bbDelay();
        bbWrite(sclPin, true);
        bbDelay();
    }

    // STOP: SDA rises while SCL is high.
    pinMode(sdaPin, OUTPUT_OPEN_DRAIN);
    bbWrite(sdaPin, false);
    bbDelay();
    bbWrite(sdaPin, true);
    bbDelay();
}

// One ACK is not enough to trust: a single marginal edge (long dupont wires,
// weak pull-ups, a bus left busy by the reset) used to decide the display was
// missing. Retry after recovering the bus before giving up.
bool probeWithRetries(uint8_t sdaPin, uint8_t sclPin, uint8_t i2cAddress) {
    constexpr uint8_t PROBE_ATTEMPTS = 3;
    for (uint8_t attempt = 0; attempt < PROBE_ATTEMPTS; attempt++) {
        if (probeI2cAddress(sdaPin, sclPin, i2cAddress)) {
            return true;
        }
        bbRecoverBus(sdaPin, sclPin);
    }
    return false;
}

// NACKs seen while driving the panel: the probe can succeed while the frames
// that follow are lost, which is exactly what a "detected but dark" display
// looks like. Counted so the boot log can tell both cases apart.
uint32_t swI2cNackCount = 0;

// STOP: SDA rises while SCL is high.
void bbStop(uint8_t sdaPin, uint8_t sclPin) {
    bbWrite(sdaPin, false);
    bbDelay();
    bbWrite(sclPin, true);
    bbDelay();
    bbWrite(sdaPin, true);
    bbDelay();
}

// A boot screen that is being drawn when the host starts talking has to be
// dropped, not finished: one 128x64 refresh takes ~110 ms here, which is already
// far longer than the window the monitor app waits for a REPL prompt. Set when a
// transfer was abandoned so push() stops trusting the panel contents.
bool transferAborted = false;

// Replacement for u8g2's own software-I2C procedure. u8x8_byte_sw_i2c takes its
// speed from the panel table: the SSD1306 128x64 entry asks for 400 kHz, which
// the Arduino HAL turns into a 2 us half period. On the jumper wires where the
// 10 us probe above is needed that is far too fast - the init sequence and
// every frame were silently lost -
// so this is the same protocol at a speed the bus survives.
uint8_t slowSwI2CByte(u8x8_t *u8x8, uint8_t msg, uint8_t arg_int, void *arg_ptr) {
    const uint8_t sdaPin = u8x8->pins[U8X8_PIN_I2C_DATA];
    const uint8_t sclPin = u8x8->pins[U8X8_PIN_I2C_CLOCK];

    switch (msg) {
        case U8X8_MSG_BYTE_INIT:
            pinMode(sdaPin, OUTPUT_OPEN_DRAIN);
            pinMode(sclPin, OUTPUT_OPEN_DRAIN);
            bbWrite(sdaPin, true);
            bbWrite(sclPin, true);
            break;

        case U8X8_MSG_BYTE_START_TRANSFER:
            transferAborted = false;
            // START: SDA falls while SCL is high.
            bbWrite(sdaPin, true);
            bbWrite(sclPin, true);
            bbDelay();
            bbWrite(sdaPin, false);
            bbDelay();
            bbWrite(sclPin, false);
            bbDelay();
            if (!bbWriteByte(sdaPin, sclPin, u8x8_GetI2CAddress(u8x8))) {
                swI2cNackCount++;
            }
            break;

        case U8X8_MSG_BYTE_SEND: {
            const uint8_t *data = (const uint8_t *)arg_ptr;
            while (arg_int > 0) {
                if (bootInterruptedNow()) {
                    // Abandon the frame between two bytes (~40 us), leave the bus
                    // idle with a STOP and let the boot code hand the port over.
                    bbStop(sdaPin, sclPin);
                    transferAborted = true;
                    return 0;
                }
                if (!bbWriteByte(sdaPin, sclPin, *data)) {
                    swI2cNackCount++;
                }
                data++;
                arg_int--;
            }
            break;
        }

        case U8X8_MSG_BYTE_END_TRANSFER:
            bbStop(sdaPin, sclPin);
            break;

        case U8X8_MSG_BYTE_SET_DC:
            break;

        default:
            return 0;
    }

    return 1;
}
} // namespace

uint32_t displaySwI2cNackCount() {
    return swI2cNackCount;
}
#endif

bool Display::begin() {
#if DISPLAY_USES_SW_I2C
    // u8g2's SW-I2C HAL configures its own pins, so only the probe is left to
    // do here. No setBusClock(): that one only applies to hardware I2C.
    if (!probeWithRetries(_sdaPin, _sclPin, address)) {
        // SSD1306 modules ship with the SA0 strap in either position (0x3C or
        // 0x3D), so retry on the other address before calling it missing.
        const uint8_t alternate = (uint8_t)(address ^ 0x01);
        if (!probeWithRetries(_sdaPin, _sclPin, alternate)) {
            return false;
        }
        address = alternate;
    }
    // u8g2's SW-I2C byte procedure sends the address u8g2 was configured with,
    // so a panel that answered on the alternate address has to be pointed at
    // explicitly (it defaults to 0x3C).
    display->setI2CAddress(address << 1);
    // And its own byte procedure is too fast for this bus (see slowSwI2CByte),
    // so swap it in before begin() sends the init sequence.
    display->getU8x8()->byte_cb = slowSwI2CByte;
#else
    // U8g2's "2ND_HW_I2C" HAL is hardwired to talk to Wire1 and only ever
    // calls Wire1.begin() with no pin args, so custom pins must be staged
    // on Wire1 before display.begin() hands off to that HAL.
    Wire1.begin(_sdaPin, _sclPin);

    // Probe before handing the bus to u8g2: a missing OLED just NACKs, and
    // driving a full framebuffer at it afterwards is pure wasted time.
    // Same SA0 strap retry as the software-I2C path above.
    Wire1.beginTransmission(address);
    if (Wire1.endTransmission() != 0) {
        const uint8_t alternate = (uint8_t)(address ^ 0x01);
        Wire1.beginTransmission(alternate);
        if (Wire1.endTransmission() != 0) {
            return false;
        }
        address = alternate;
    }

    display->setI2CAddress(address << 1);
    // The default 100 kHz takes ~100 ms per full 128x64 refresh, which makes
    // the serial log fall behind on POST code bursts.
    display->setBusClock(DISPLAY_I2C_CLOCK);
#endif
    display->begin();

    initialized = true;
    applyOrientation();
    return true;
}

void Display::applyOrientation() {
    display->setDisplayRotation(mirrored ? U8G2_R2 : U8G2_R0);
    display->clearBuffer();
    // The shadow describes the old orientation; the next push has to send it all.
    panelShadowValid = false;
}

void Display::printMessage(const char* header, const char *text, int durationMs) {
    if (!initialized) {
        return;
    }

    clear();

    // Centred in the panel, so a message reads the same during the boot screens
    // and on the 64-row module this fork targets.
    const int16_t mid = display->getDisplayHeight() / 2;

    display->setFont(FONT_SMALL);
    // The FW banner ("v0.5.0+1.g5e56cf7.dev 20261128") is wider than a 128 px
    // panel in this font, so messages that don't fit drop to a narrower one
    // instead of running off both edges.
    const bool tiny = display->getStrWidth(header) > display->getDisplayWidth()
        || display->getStrWidth(text) > display->getDisplayWidth();
    if (tiny) {
        display->setFont(FONT_TINY);
    }

    // Line spacing follows the font: a 6 px font sits in the two rows the
    // 6x10 layout used, a 4 px one would leave a hole in the middle.
    printCenteredH(header, tiny ? mid - 2 : mid - 4);
    printCenteredH(text, tiny ? mid + 10 : mid + 12);
    push();

    if (durationMs > 0) {
        waitMs(durationMs);
        clear();
    }
}

// Two-colour panel layout: labels sit inside the yellow band, the large text is
// centred in the blue area below it.
static constexpr int16_t BAND_BASELINE = 12;
static constexpr int16_t BOOT_TITLE_BASELINE = 46;
// Baselines of the three-step guide that fills the blue area: they sit 12 px
// apart so the 6x10 font keeps a visible blank row between lines.
static constexpr int16_t GUIDE_LINE_BASELINES[3] = {30, 42, 54};

// Author slide: pixels per step, and the pause before it starts so the band
// label can be read before the name arrives.
static constexpr int16_t AUTHOR_SLIDE_STEP = 8;
static constexpr uint16_t AUTHOR_SLIDE_STEP_MS = 40;
static constexpr uint16_t AUTHOR_LEAD_IN_MS = 700;

void Display::printFwBanner(const char *version, const char *date, int durationMs) {
    if (!initialized) {
        return;
    }

    clear();

    // "FW" lives in the yellow band, the rest of the banner in the blue area.
    display->setFont(FONT_SMALL);
    printCenteredH("FW", BAND_BASELINE);

    // The version string is the one that can outgrow the panel; the date is
    // short and stays in the normal font.
    if (display->getStrWidth(version) > display->getDisplayWidth()) {
        display->setFont(FONT_TINY);
    }
    printCenteredH(version, YELLOW_BAND_ROWS + 18);
    display->setFont(FONT_SMALL);
    printCenteredH(date, YELLOW_BAND_ROWS + 34);
    push();

    if (durationMs > 0) {
        waitMs(durationMs);
        clear();
    }
}

void Display::printBootTitle(const char *title, int durationMs) {
    if (!initialized) {
        return;
    }

    clear();

    // Blue area only: the band is left black on purpose.
    display->setFont(FONT_LARGE);
    printCenteredH(title, BOOT_TITLE_BASELINE);
    push();

    if (durationMs > 0) {
        waitMs(durationMs);
        clear();
    }
}

void Display::drawBootAuthorFrame(const char *bandText, const char *author, int16_t authorX) {
    clear();

    display->setFont(FONT_SMALL);
    printCenteredH(bandText, BAND_BASELINE);
    display->setFont(FONT_LARGE);
    display->drawStr(authorX, BOOT_TITLE_BASELINE, author);
    push();
}

void Display::printBootAuthor(const char *bandText, const char *author, int durationMs) {
    if (!initialized) {
        return;
    }

    display->setFont(FONT_LARGE);
    const int16_t width = display->getDisplayWidth();
    const int16_t authorWidth = display->getStrWidth(author);
    // A name wider than the panel is left-anchored rather than centred off it.
    const int16_t targetX = authorWidth < width ? (width - authorWidth) / 2 : 0;

    // Band label alone first (the name starts just past the right edge), then
    // the name slides in until it is centred.
    drawBootAuthorFrame(bandText, author, width);
    waitMs(AUTHOR_LEAD_IN_MS);

    // Every frame is a display refresh, so a slide that keeps going after the
    // interrupt would delay the REPL answer by hundreds of milliseconds.
    bool interrupted = bootInterruptedNow();
    for (int16_t x = width - AUTHOR_SLIDE_STEP; !interrupted && x > targetX; x -= AUTHOR_SLIDE_STEP) {
        drawBootAuthorFrame(bandText, author, x);
        waitMs(AUTHOR_SLIDE_STEP_MS);
        interrupted = bootInterruptedNow();
    }
    if (interrupted) {
        return;
    }
    drawBootAuthorFrame(bandText, author, targetX);

    if (durationMs > 0) {
        waitMs(durationMs);
        clear();
    }
}

void Display::printBootLines(const char *bandText, const char *text, int durationMs) {
    if (!initialized) {
        return;
    }

    clear();

    display->setFont(FONT_SMALL);
    printCenteredH(bandText, BAND_BASELINE);
    // A line that does not fit drops to the narrow font instead of running off
    // both edges of the panel.
    if (display->getStrWidth(text) > display->getDisplayWidth()) {
        display->setFont(FONT_TINY);
    }
    printCenteredH(text, (YELLOW_BAND_ROWS + display->getDisplayHeight()) / 2 + 4);
    push();

    if (durationMs > 0) {
        waitMs(durationMs);
        clear();
    }
}

void Display::printAppGuide(const char *bandText, const char *line1, const char *line2,
                            const char *line3, int durationMs) {
    if (!initialized) {
        return;
    }

    clear();

    display->setFont(FONT_SMALL);
    printCenteredH(bandText, BAND_BASELINE);

    // One font for the whole step list: dropping only the line that overflows
    // would make the list look uneven.
    const char *lines[3] = {line1, line2, line3};
    for (uint8_t i = 0; i < 3; i++) {
        if (display->getStrWidth(lines[i]) > display->getDisplayWidth()) {
            display->setFont(FONT_TINY);
            break;
        }
    }
    for (uint8_t i = 0; i < 3; i++) {
        printCenteredH(lines[i], GUIDE_LINE_BASELINES[i]);
    }

    push();

    if (durationMs > 0) {
        waitMs(durationMs);
        clear();
    }
}

int16_t Display::bandTextWidth(const char *text) {
    if (!initialized) {
        return 0;
    }

    display->setFont(FONT_SMALL);
    return (int16_t)display->getStrWidth(text);
}

void Display::drawBandMarquee(const char *text, int16_t x) {
    if (!initialized) {
        return;
    }

    display->setFont(FONT_SMALL);
    // Clear just the band: the idle logo sits in the blue area and must stay.
    display->setDrawColor(0);
    display->drawBox(0, 0, display->getDisplayWidth(), YELLOW_BAND_ROWS);
    display->setDrawColor(1);
    display->drawStr(x, BAND_BASELINE, text);
    // Only the band rows differ from what the panel shows, so push() sends one
    // 16-row strip instead of the whole frame.
    push();
}

void Display::drawXbm(int16_t x, int16_t y, uint8_t width, uint8_t height, const uint8_t *bitmap) {
    if (!initialized) {
        return;
    }

    display->drawXBMP(x, y, width, height, bitmap);
}

void Display::flush() {
    push();
}

void Display::push() {
    if (!initialized) {
        return;
    }

    // Nothing more may be drawn once the host starts talking: boot screens give
    // up the panel immediately, and the boot animation (which finishes a frame
    // per refresh) stops sending right away.
    if (bootInterruptedNow()) {
        panelShadowValid = false;
        return;
    }

    u8g2_t *u8g2Ptr = display->getU8g2();
    // u8g2's full framebuffer is page-major: one byte per column, one page per
    // 8 pixel rows (byte bit 0 = top row of the page), 128 bytes per page here.
    const uint8_t pageBytes = display->getDisplayWidth();
    const uint8_t pages = (uint8_t)(display->getDisplayHeight() / 8);
    const uint16_t bufferBytes = (uint16_t)pageBytes * pages;
    uint8_t *buffer = display->getBufferPtr();

    // Partial updates rely on the full framebuffer mode; in the tile modes
    // u8g2_UpdateDisplayArea() does nothing at all, so fall back to a full
    // transfer rather than silently freezing the panel.
    if (u8g2Ptr->tile_buf_height != u8g2_GetU8x8(u8g2Ptr)->display_info->tile_height
        || bufferBytes > PANEL_SHADOW_BYTES) {
        display->sendBuffer();
        panelShadowValid = false;
        return;
    }

    if (!panelShadowValid) {
        display->sendBuffer();
        memcpy(panelShadow, buffer, bufferBytes);
        panelShadowValid = true;
        return;
    }

    for (uint8_t page = 0; page < pages; page++) {
        const uint8_t *newPage = buffer + page * pageBytes;
        const uint8_t *oldPage = panelShadow + page * pageBytes;
        uint8_t first = 0;
        uint8_t last = 0;
        bool dirty = false;

        for (uint8_t i = 0; i < pageBytes; i++) {
            if (newPage[i] != oldPage[i]) {
                if (!dirty) {
                    first = i;
                    dirty = true;
                }
                last = i;
            }
        }
        if (!dirty) {
            continue;
        }

        // u8g2 addresses this panel in 8x8 tiles, so the dirty byte range is
        // widened to whole tiles and only that window of the page is sent.
        const uint8_t tx = (uint8_t)(first / 8);
        const uint8_t tw = (uint8_t)((last / 8) - tx + 1);
        u8g2_UpdateDisplayArea(u8g2Ptr, tx, page, tw, 1);
    }

    // A transfer dropped mid-frame (see slowSwI2CByte) leaves the panel showing
    // something else than the shadow copy, so the next push sends everything.
#if DISPLAY_USES_SW_I2C
    if (transferAborted) {
        panelShadowValid = false;
        return;
    }
#endif

    memcpy(panelShadow, buffer, bufferBytes);
}

void Display::printCenteredH(const char *text, int16_t y) {
    if (!initialized) {
        return;
    }

    int16_t w = display->getStrWidth(text);
    // A string that is still wider than the panel would otherwise be centred
    // at a negative x and lose its beginning; keep it anchored to the left so
    // the start stays readable.
    int16_t x = (display->getDisplayWidth() - w) / 2;
    if (x < 0) {
        x = 0;
    }
    display->drawStr(x, y, text);
}

void Display::resetCodeHistory() {
    historyCodes[0] = historyCodes[1] = 0;
    historyFlavors[0] = historyFlavors[1] = nullptr;
    codeSeq = 0;
}

void Display::printCode(uint64_t code, const char *flavor) {
    if (!initialized) {
        return;
    }

    // A console streams codes far faster than a person can write them down, so the
    // two codes before this one stay on the panel: that is the space the 128x32
    // modules did not have, and what made upstream rotate the whole screen.
    if (codeSeq < UINT16_MAX) {
        codeSeq++;
    }

    clear();

    // Yellow band: flavor on the left, position in this session on the right.
    display->setFont(FONT_SMALL);
    display->drawStr(0, BAND_BASELINE, flavor);
    char seqBuf[8];
    snprintf(seqBuf, sizeof(seqBuf), "#%u", (unsigned)codeSeq);
    const int16_t seqWidth = (int16_t)display->getStrWidth(seqBuf);
    display->drawStr((int16_t)(display->getDisplayWidth() - seqWidth), BAND_BASELINE, seqBuf);

    // Blue area: the two previous codes, oldest on top. Baselines 26 and 36 keep
    // them clear of the band seam and of the large line below.
    static constexpr int16_t HISTORY_BASELINES[2] = {26, 36};
    for (uint8_t i = 0; i < 2; i++) {
        if (historyFlavors[i] == nullptr) {
            continue;
        }
        char lineBuf[CODEBUF_SZ + 8];
        snprintf(lineBuf, sizeof(lineBuf), "%s %04llX", historyFlavors[i],
                 (unsigned long long)historyCodes[i]);
        printCenteredH(lineBuf, HISTORY_BASELINES[i]);
    }

    // Newest code, large, on the last line the 22 px font fits.
    snprintf(codeBuf, CODEBUF_SZ, "%04llX", (unsigned long long)code);
    display->setFont(FONT_LARGE);
    printCenteredH(codeBuf, display->getDisplayHeight() - 4);

    push();

    // Only after drawing: this code is the "new" one, the two on screen were
    // already history when the frame was composed.
    historyFlavors[1] = historyFlavors[0];
    historyCodes[1] = historyCodes[0];
    historyFlavors[0] = flavor;
    historyCodes[0] = code;
}

#include "display.h"

#define FONT_SMALL u8g2_font_6x10_tf
#define FONT_LARGE u8g2_font_profont22_tr

#define DISPLAY_I2C_CLOCK 400000UL

#if DISPLAY_USES_SW_I2C
namespace {
// Minimal bit-banged I2C master, only used to check whether an OLED answers
// its address. u8g2 drives the bus itself once begin() returns true; on these
// targets the single I2C peripheral is already taken by the Xbox slave bus, so
// there is no Wire instance left to probe with.
constexpr uint8_t BITBANG_DELAY_US = 5;

void bbDelay() { delayMicroseconds(BITBANG_DELAY_US); }

// SDA must only change while SCL is low, so the slave sees stable data.
void bbWriteBit(uint8_t sdaPin, uint8_t sclPin, bool level) {
    digitalWrite(sdaPin, level ? HIGH : LOW);
    bbDelay();
    digitalWrite(sclPin, HIGH);
    bbDelay();
    digitalWrite(sclPin, LOW);
    bbDelay();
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
    digitalWrite(sclPin, HIGH);
    bbDelay();
    const bool ack = digitalRead(sdaPin) == LOW;
    digitalWrite(sclPin, LOW);
    bbDelay();
    pinMode(sdaPin, OUTPUT_OPEN_DRAIN);
    digitalWrite(sdaPin, HIGH);
    bbDelay();
    return ack;
}

// The lines are open-drain: HIGH only releases the pin and relies on the
// display module's pull-ups, so a missing display reads as "no ACK".
bool probeI2cAddress(uint8_t sdaPin, uint8_t sclPin, uint8_t i2cAddress) {
    pinMode(sdaPin, OUTPUT_OPEN_DRAIN);
    pinMode(sclPin, OUTPUT_OPEN_DRAIN);
    digitalWrite(sdaPin, HIGH);
    digitalWrite(sclPin, HIGH);
    bbDelay();

    // START: SDA falls while SCL is high.
    digitalWrite(sdaPin, LOW);
    bbDelay();
    digitalWrite(sclPin, LOW);
    bbDelay();

    const bool ack = bbWriteByte(sdaPin, sclPin, (uint8_t)(i2cAddress << 1));

    // STOP: SDA rises while SCL is high.
    digitalWrite(sdaPin, LOW);
    bbDelay();
    digitalWrite(sclPin, HIGH);
    bbDelay();
    digitalWrite(sdaPin, HIGH);
    bbDelay();

    return ack;
}
} // namespace
#endif

bool Display::begin() {
#if DISPLAY_USES_SW_I2C
    // u8g2's SW-I2C HAL configures its own pins, so only the probe is left to
    // do here. No setBusClock()/setI2CAddress(): both only apply to hardware
    // I2C, the software HAL is fixed to the SSD1306 default address.
    if (!probeI2cAddress(_sdaPin, _sclPin, address)) {
        return false;
    }
#else
    // U8g2's "2ND_HW_I2C" HAL is hardwired to talk to Wire1 and only ever
    // calls Wire1.begin() with no pin args, so custom pins must be staged
    // on Wire1 before display.begin() hands off to that HAL.
    Wire1.begin(_sdaPin, _sclPin);

    // Probe before handing the bus to u8g2: a missing OLED just NACKs, and
    // driving a full framebuffer at it afterwards is pure wasted time.
    Wire1.beginTransmission(address);
    if (Wire1.endTransmission() != 0) {
        return false;
    }

    display.setI2CAddress(address << 1);
    // The default 100 kHz takes ~50 ms per full 128x32 refresh, which makes
    // the serial log fall behind on POST code bursts.
    display.setBusClock(DISPLAY_I2C_CLOCK);
#endif
    display.begin();

    initialized = true;
    setRotation(currentRotation);
    return true;
}

void Display::printMessage(const char* header, const char *text, int durationMs) {
    if (!initialized) {
        return;
    }

    DisplayRotation prevRotation = currentRotation;

    clear();
    setRotation(DISPLAY_LANDSCAPE);

    display.setFont(FONT_SMALL);
    printCenteredH(header, 12);
    printCenteredH(text, 28);
    display.sendBuffer();

    if (durationMs > 0) {
        delay(durationMs);
        clear();
    }

    setRotation(prevRotation);
}

void Display::printCenteredH(const char *text, int16_t y) {
    if (!initialized) {
        return;
    }

    int16_t w = display.getStrWidth(text);
    display.drawStr((display.getDisplayWidth() - w) / 2, y, text);
}

void Display::printCode(uint64_t code, const char *flavor) {
    if (!initialized) {
        return;
    }

    if (isDisplayPortrait() && cursorY >= display.getDisplayWidth()) {
        clear();
    }
    else if (isDisplayLandscape()) {
        // On portrait mode we want to keep older lines
        clear();
    }

    snprintf(codeBuf, CODEBUF_SZ, "%04llX", (unsigned long long)code);

    if (isDisplayLandscape()) {
        display.setFont(FONT_LARGE);
        printCenteredH(codeBuf, display.getDisplayHeight() - 4);

        // Print Code flavor in the top-left corner
        display.setFont(FONT_SMALL);
        display.drawStr(0, 8, flavor);
    } else {
        display.setFont(FONT_SMALL);
        cursorY += display.getMaxCharHeight() + 1;
        display.drawStr(0, cursorY, codeBuf);
    }

    display.sendBuffer();
}

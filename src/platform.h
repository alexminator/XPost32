#pragma once

// ESP32 platform glue:
// - 64-bit microsecond clock
// - reboot (no UF2/BOOTSEL flow: flashing goes through esptool's DTR/RTS reset)
// - task layout, independent of the number of cores: setupReceiver()/
//   loopReceiver() run in their own FreeRTOS task on core 0, while the Arduino
//   loop task runs on core 1 wherever it exists. The I2C slave reception itself
//   stays interrupt/queue driven by the Wire driver on both layouts.
// - validation of user-supplied I2C pin pairs, so bad input is rejected before
//   Wire.begin() is called with it.

#include <Arduino.h>

#if !defined(ARDUINO_ARCH_ESP32)
#error "Unsupported platform - only ESP32-family targets are supported (ESP32, ESP32-S2, ESP32-S3, ESP32-C3, ESP32-C6, ...)"
#endif

#include <Preferences.h>
#include <esp_system.h>
#include <esp_timer.h>
#include <freertos/FreeRTOS.h>
#include <freertos/task.h>
#include <soc/soc_caps.h>

static inline uint64_t now_us64() { return (uint64_t)esp_timer_get_time(); }

/* Device identity for the desktop app (serial protocol v2) */

// The eFuse MAC is the only per-board identifier the chip exposes. Formatting it
// MSB-first gives the same string esptool and the router's client list print.
static inline void platformMacString(char *out, size_t outLen) {
    const uint64_t mac = ESP.getEfuseMac();
    snprintf(out, outLen, "%02X:%02X:%02X:%02X:%02X:%02X",
             (uint8_t)(mac >> 40), (uint8_t)(mac >> 32), (uint8_t)(mac >> 24),
             (uint8_t)(mac >> 16), (uint8_t)(mac >> 8), (uint8_t)mac);
}

// One NVS write per boot buys the app a way to tell "the board restarted" from
// "a different board plugged in", which is otherwise invisible after the C3's
// DTR/RTS reset. A sector tolerates ~100k erases, so this is not a wear concern.
static inline uint32_t platformBootCount() {
    Preferences prefs;
    if (!prefs.begin("xpost32", false)) {
        return 1;  // NVS unavailable: every boot looks like the first one
    }
    const uint32_t boot = prefs.getUInt("boot", 0) + 1;
    prefs.putUInt("boot", boot);
    prefs.end();
    return boot;
}

// Why the chip started. "usb" is the DTR/RTS auto-reset a host triggers when it
// closes the port, so the app can explain a reconnect instead of looking broken.
static inline const char *platformResetReasonName() {
    switch (esp_reset_reason()) {
        case ESP_RST_POWERON: return "poweron";
        case ESP_RST_EXT: return "external";
        case ESP_RST_SW: return "software";
        case ESP_RST_PANIC: return "panic";
        case ESP_RST_INT_WDT: return "int_wdt";
        case ESP_RST_TASK_WDT: return "task_wdt";
        case ESP_RST_WDT: return "wdt";
        case ESP_RST_DEEPSLEEP: return "deepsleep";
        case ESP_RST_BROWNOUT: return "brownout";
        case ESP_RST_SDIO: return "sdio";
        case ESP_RST_USB: return "usb";
        default: return "other";
    }
}

// Classic ESP32 has no UF2/BOOTSEL flow reachable from firmware, flashing goes
// through esptool's DTR/RTS auto-reset instead. Plain restart is the closest
// equivalent.
static inline void rebootToBootloader() { ESP.restart(); }

void setupReceiver();
void loopReceiver();

static void receiver_task(void *) {
    setupReceiver();
    for (;;) {
        loopReceiver();
        // Yields one tick so lower-priority tasks (IDLE, which feeds the task
        // watchdog) get the CPU on single-core parts, where this task shares
        // core 0 with the Arduino loop task.
        vTaskDelay(1);
    }
}

// Core 0 on every target:
// - Dual-core (ESP32, ESP32-S3): the Arduino loop task is pinned to core 1 by
//   the core itself (CONFIG_ARDUINO_RUNNING_CORE), so this task gets core 0 to
//   itself and reception + serial logging run truly in parallel.
// - Single-core (ESP32-S2, ESP32-C3, ESP32-C6, ESP32-H2): there is no core 1 and
//   pinning to it would assert, so both tasks live on core 0 and FreeRTOS
//   time-slices them every tick.
static inline void platformStartReceiver() {
    xTaskCreatePinnedToCore(receiver_task, "post_rx", 4096, NULL, 1, NULL, 0);
}

// ESP32's I2C is routed through the GPIO matrix, so almost any GPIO works for
// either role - the hard rules are: the pin has to exist, it has to be able to
// drive an open-drain line, and it must not be one the board itself needs.
// SOC_GPIO_VALID_OUTPUT_GPIO_MASK covers the first two for every ESP32 variant
// (classic ESP32's input-only GPIO34-39, the pins that don't exist on the S3,
// ...), so no per-chip table is needed for those.
#if defined(CONFIG_IDF_TARGET_ESP32C3)
// GPIO11 is VDD_SPI (flash power), GPIO12-17 are the SPI flash lines and
// GPIO18/19 carry the native USB this build uses for Serial.
static constexpr uint64_t I2C0_RESERVED_PINS = 0x1FFULL << 11;
#else
static constexpr uint64_t I2C0_RESERVED_PINS = 0;
#endif

static inline constexpr bool isValidI2C0Pin(uint8_t pin) {
    return pin < SOC_GPIO_PIN_COUNT
        && ((SOC_GPIO_VALID_OUTPUT_GPIO_MASK >> pin) & 0x01ULL) != 0
        && ((I2C0_RESERVED_PINS >> pin) & 0x01ULL) == 0;
}
static inline constexpr bool isValidI2C0Pins(uint8_t sda, uint8_t scl) {
    return sda != scl && isValidI2C0Pin(sda) && isValidI2C0Pin(scl);
}

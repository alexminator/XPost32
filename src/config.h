#pragma once

#include <Arduino.h>
#include <EEPROM.h>
#include <CRC.h>

#define CFG_VERSION  5
#define CONFIG_ADDR  0x0
#define EEPROM_SIZE  256
#define CONFIG_MAGIC 0x30474643 // CFG0

typedef struct {
    uint32_t magic;                  /* 0x00 */
    uint8_t version;                 /* 0x04 */
    uint8_t data_length;             /* 0x05 */
    uint16_t checksum;               /* 0x06 */
} ConfigHeader, *PConfigHeader;      /* Total len: 0x08 */

typedef struct {
    uint8_t  disp_mirrored;          /* 0x00 */
    uint8_t  serial_print_colors;    /* 0x01 */
    uint8_t  post_print_timestamps;  /* 0x02 */
    uint8_t  xbox_sda_pin;           /* 0x03 */
    uint8_t  xbox_scl_pin;           /* 0x04 */
} ConfigData, *PConfigData;          /* Total len: 0x05 */

const uint8_t CFG_HEADER_SIZE = sizeof(ConfigHeader);
const uint8_t CFG_DATA_SIZE = sizeof(ConfigData);

// Default configuration values
const ConfigData DEFAULT_CONFIG = {
    .disp_mirrored = 0,
    .serial_print_colors = 1,
    .post_print_timestamps = 1,
    .xbox_sda_pin = PIN_SDA_XBOX,
    .xbox_scl_pin = PIN_SCL_XBOX,
};

class Config {
    public:
        bool begin() {
            if (!EEPROM.begin(EEPROM_SIZE)) {
                initDefaultConfig();
                return false;
            }
            ConfigHeader tmpHeader = {0};
            EEPROM.get(CONFIG_ADDR, tmpHeader);

            if (tmpHeader.magic != CONFIG_MAGIC) {
                // Invalid config, initialize with defaults
                initDefaultConfig();
                return true;
            }

            if (tmpHeader.version < CFG_VERSION) {
                // upgradeConfig() reads the old (smaller) data itself, since
                // its on-disk layout/size differs from the current one, then
                // saves it back out in the current layout.
                if (!upgradeConfig(tmpHeader)) {
                    initDefaultConfig();
                }
                return true;
            }

            if (tmpHeader.data_length != CFG_DATA_SIZE) {
                // Invalid config, initialize with defaults
                initDefaultConfig();
                return true;
            }

            // Read data
            EEPROM.get(CONFIG_ADDR + CFG_HEADER_SIZE, data);

            // Verify checksum
            uint16_t calcChecksum = calcCRC16((uint8_t*)&data, CFG_DATA_SIZE);
            if (calcChecksum != tmpHeader.checksum) {
                // Checksum mismatch, initialize with defaults
                initDefaultConfig();
                return true;
            }

            header = tmpHeader;
            initialized = true;
            return true;
        }

        bool save() {
            if (!initialized) return false;
            
            // Calculate new checksum
            header.checksum = calcCRC16((uint8_t*)&data, CFG_DATA_SIZE);
            
            // Write header and data
            EEPROM.put(CONFIG_ADDR, header);
            EEPROM.put(CONFIG_ADDR + CFG_HEADER_SIZE, data);
            // ESP32's EEPROM is emulated in flash: nothing lands until commit().
            return EEPROM.commit();
        }

        // Getters
        bool isDisplayMirrored() const { return data.disp_mirrored; }
        bool isSerialPrintColors() const { return data.serial_print_colors; }
        bool isPostPrintTimestamps() const { return data.post_print_timestamps; }
        uint8_t getXboxSdaPin() const { return data.xbox_sda_pin; }
        uint8_t getXboxSclPin() const { return data.xbox_scl_pin; }

        // Setters
        void setDisplayMirrored(bool value) { data.disp_mirrored = value; }
        void setSerialPrintColors(bool value) { data.serial_print_colors = value; }
        void setPostPrintTimestamps(bool value) { data.post_print_timestamps = value; }
        void setXboxI2CPins(uint8_t sda, uint8_t scl) { data.xbox_sda_pin = sda; data.xbox_scl_pin = scl; }

        // Togglers
        void toggleDisplayMirrored() { data.disp_mirrored = !data.disp_mirrored; }
        void toggleSerialPrintColors() { data.serial_print_colors = !data.serial_print_colors; }
        void togglePostPrintTimestamps() { data.post_print_timestamps = !data.post_print_timestamps; }

    private:
        bool initialized = false;
        ConfigHeader header = {0};
        ConfigData data = {0};

        void initDefaultConfig() {
            header.magic = CONFIG_MAGIC;
            header.version = CFG_VERSION;
            header.data_length = CFG_DATA_SIZE;
            data = DEFAULT_CONFIG;
            initialized = true;
        }

        bool upgradeConfig(ConfigHeader& oldHeader) {
            // Perform version-specific upgrades
            switch (oldHeader.version) {
                case 1: {
                    // v1's ConfigData was 4 bytes (no xbox_sda_pin/xbox_scl_pin
                    // yet). Read exactly that many bytes so we don't pull in
                    // unrelated flash contents past the old struct's length.
                    struct {
                        uint8_t disp_mirrored;
                        uint8_t disp_rotation_portrait;  // read and ignored (see v4)
                        uint8_t serial_print_colors;
                        uint8_t post_print_timestamps;
                    } oldData = {0};
                    EEPROM.get(CONFIG_ADDR + CFG_HEADER_SIZE, oldData);
                    data.disp_mirrored = oldData.disp_mirrored;
                    data.serial_print_colors = oldData.serial_print_colors;
                    data.post_print_timestamps = oldData.post_print_timestamps;
                    data.xbox_sda_pin = DEFAULT_CONFIG.xbox_sda_pin;
                    data.xbox_scl_pin = DEFAULT_CONFIG.xbox_scl_pin;
                    break;
                }

                case 2: {
                    // v2 added the Xbox pin pair.
                    struct {
                        uint8_t disp_mirrored;
                        uint8_t disp_rotation_portrait;  // read and ignored (see v4)
                        uint8_t serial_print_colors;
                        uint8_t post_print_timestamps;
                        uint8_t xbox_sda_pin;
                        uint8_t xbox_scl_pin;
                    } oldData = {0};
                    EEPROM.get(CONFIG_ADDR + CFG_HEADER_SIZE, oldData);
                    data.disp_mirrored = oldData.disp_mirrored;
                    data.serial_print_colors = oldData.serial_print_colors;
                    data.post_print_timestamps = oldData.post_print_timestamps;
                    data.xbox_sda_pin = oldData.xbox_sda_pin;
                    data.xbox_scl_pin = oldData.xbox_scl_pin;
                    break;
                }

                case 3: {
                    // v3 carried a flag selecting the panel geometry. Only one
                    // panel size is supported now, so the flag is dropped and
                    // the rest of the settings are kept.
                    struct {
                        uint8_t disp_mirrored;
                        uint8_t disp_rotation_portrait;  // read and ignored (see v4)
                        uint8_t serial_print_colors;
                        uint8_t post_print_timestamps;
                        uint8_t xbox_sda_pin;
                        uint8_t xbox_scl_pin;
                        uint8_t disp_64_rows;  // read and ignored
                    } oldData = {0};
                    EEPROM.get(CONFIG_ADDR + CFG_HEADER_SIZE, oldData);
                    data.disp_mirrored = oldData.disp_mirrored;
                    data.serial_print_colors = oldData.serial_print_colors;
                    data.post_print_timestamps = oldData.post_print_timestamps;
                    data.xbox_sda_pin = oldData.xbox_sda_pin;
                    data.xbox_scl_pin = oldData.xbox_scl_pin;
                    break;
                }

                case 4: {
                    // v4 held a portrait flag for the 128x32 layout. The panel is
                    // fixed landscape now (128x64 has room for the history), so
                    // the flag is dropped: a config saved while portrait was ON
                    // must not be reinterpreted as something else. Everything
                    // after it moves down one byte in the current layout.
                    struct {
                        uint8_t disp_mirrored;
                        uint8_t disp_rotation_portrait;  // dropped
                        uint8_t serial_print_colors;
                        uint8_t post_print_timestamps;
                        uint8_t xbox_sda_pin;
                        uint8_t xbox_scl_pin;
                    } oldData = {0};
                    EEPROM.get(CONFIG_ADDR + CFG_HEADER_SIZE, oldData);
                    data.disp_mirrored = oldData.disp_mirrored;
                    data.serial_print_colors = oldData.serial_print_colors;
                    data.post_print_timestamps = oldData.post_print_timestamps;
                    data.xbox_sda_pin = oldData.xbox_sda_pin;
                    data.xbox_scl_pin = oldData.xbox_scl_pin;
                    break;
                }

                default:
                    return false; // Unknown version
            }

            // Update version number and length
            oldHeader.version = CFG_VERSION;
            oldHeader.data_length = CFG_DATA_SIZE;
            header = oldHeader;
            initialized = true;
            return save();
        }
};

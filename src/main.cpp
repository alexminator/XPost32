#include <atomic>

#include "U8g2lib.h"
#include "common.h"
#include "colors.h"
#include "codes.h"
#include "config.h"
#include "platform.h"
#include "post_anim.h"

#ifndef __FW_VERSION__
#define FW_VERSION "unknown version"
#else
#define FW_VERSION __FW_VERSION__
#endif

#ifndef __BUILD_DATE__
#define BUILD_DATE 0
#else
#define BUILD_DATE __BUILD_DATE__
#endif


#define PRINT_COLOR(c, x)                       \
    do {                                        \
        if (cfg.isSerialPrintColors()) {        \
            Serial.print(c);                    \
            x;                                  \
            Serial.print(COLOR_RESET);          \
        }                                       \
    } while (0)


namespace {

// Single-producer (loop task) / single-consumer (receiver task) mailbox.
// A single-slot exchange() drops a message whenever the loop task queues twice
// before the receiver task polls - e.g. a pending SET_I2C0_PINS being
// overwritten by RESET_TIMESTAMP when POST monitoring restarts.
constexpr uint8_t MSG_QUEUE_CAPACITY = 8;

class CoreMailbox {
public:
    bool push(uint32_t msg) {
        const uint8_t head = _head.load(std::memory_order_relaxed);
        const uint8_t next = (uint8_t)((head + 1) % MSG_QUEUE_CAPACITY);
        if (next == _tail.load(std::memory_order_acquire)) {
            return false; // full
        }
        _slots[head].store(msg, std::memory_order_relaxed);
        _head.store(next, std::memory_order_release);
        return true;
    }

    bool pop(uint32_t *msg) {
        const uint8_t tail = _tail.load(std::memory_order_relaxed);
        if (tail == _head.load(std::memory_order_acquire)) {
            return false; // empty
        }
        *msg = _slots[tail].load(std::memory_order_relaxed);
        _tail.store((uint8_t)((tail + 1) % MSG_QUEUE_CAPACITY), std::memory_order_release);
        return true;
    }

private:
    std::atomic<uint32_t> _slots[MSG_QUEUE_CAPACITY];
    std::atomic<uint8_t> _head{0};
    std::atomic<uint8_t> _tail{0};
};

} // namespace

// Messages from the loop task to the receiver task
CoreMailbox msgToReceiver;

SegmentData currentSegData = {0};
bool postMonitorRunning = false;

// Boot credits dwell times: the title alone, the author screen, then the clone
// notice.
constexpr uint16_t CREDITS_TITLE_MS = 2500;
constexpr uint16_t CREDITS_AUTHORS_MS = 3000;
constexpr uint16_t CREDITS_CLONE_MS = 2500;

// Fixed-size command buffer: no heap churn in a REPL that lives for the whole
// uptime, and no unbounded growth from a stuck key. 64 bytes fit the longest
// protocol v2 line ('set cfg mirror=0 portrait=0 ts=0 colors=1' is 43).
constexpr uint8_t REPL_BUFFER_SIZE = 64;
char inputBuffer[REPL_BUFFER_SIZE] = {0};
uint8_t inputLen = 0;
// A CRLF terminal sends '\r' followed by '\n'; remembering the last char keeps
// the second one from being handled as another (empty) line.
char lastReplChar = 0;
uint8_t pendingI2C0Sda = 0;
uint8_t pendingI2C0Scl = 0;

// Set once the host sent 'hello'. From then on the POST monitor parses whole
// lines too, so 'ping'/'bye'/'set cfg' work while codes are streaming. Without
// it the legacy single-key shortcuts and XboxPostcodeMonitor's byte sequence
// stay exactly as they were - that is the compatibility guarantee of v2.
bool proto2Active = false;
// Read once in setup(): '@boot' must not touch NVS on every hello/ping.
uint32_t deviceBootCounter = 1;
// Whether the panel answered the probe; '@display' reports it so the app can
// warn about a board running without an OLED.
bool displayPresent = false;
// 'boot' is not a State in the enum (the splash and credits run inside setup()),
// so the phase reported to the app needs its own flag.
bool bootFinished = false;

// NOTE: Replace with your specific display if needed
// One setup only: the 0.96" module, an SSD1306 with 128x64 pixels.
#if DISPLAY_USES_SW_I2C
// Only one I2C controller on this target and it is busy with the Xbox slave
// bus, so the OLED is bit-banged: SW-I2C takes (clock, data) pin order.
U8G2 displayInstance = U8G2_SSD1306_128X64_NONAME_F_SW_I2C(U8G2_R0, PIN_SCL_DISP, PIN_SDA_DISP, U8X8_PIN_NONE);
#else
U8G2 displayInstance = U8G2_SSD1306_128X64_NONAME_F_2ND_HW_I2C(U8G2_R0, U8X8_PIN_NONE);
#endif

Display display(SSD1306_DISP_ADDRESS, PIN_SDA_DISP, PIN_SCL_DISP, displayInstance);

Config cfg;
RuntimeState runtimeState(display);

void print(const char* header, const char *text, int durationMs = 0) {
    Serial.printf("%s: %s\r\n", header, text);
    runtimeState.display()->printMessage(header, text, durationMs);
}

// Serial-only version line: the REPL 'version' command must not touch the panel,
// because the monitor app asks for it in the middle of its connect sequence and a
// redraw there would replace the screen it is about to use.
void printFwVersionSerial() {
    char dateString[12];
    snprintf(dateString, sizeof(dateString), "%lu", (unsigned long)BUILD_DATE);
    Serial.printf("FW: %s %s\r\n", FW_VERSION, dateString);
}

void printFwVersion(bool startup = false) {
    char dateString[12];
    snprintf(dateString, sizeof(dateString), "%lu", (unsigned long)BUILD_DATE);

    // Serial keeps the single-line form it always had; the panel splits it into
    // three lines so the version fits without shrinking the whole banner.
    printFwVersionSerial();
    // Only delay the print on startup. "FW" goes inside the yellow band, the
    // version and build date each on a line of the blue area.
    runtimeState.display()->printFwBanner(FW_VERSION, dateString, startup ? 2000 : 0);
}

// Set when a host started talking while the boot screens were up: the remaining
// screens are skipped so the REPL can answer it (delays are pre-empted through
// Display::setBootWaitHook, so this is true as soon as bytes arrive).
bool bootInterrupted = false;

bool bootWaitInterrupt() {
    if (Serial.available() > 0) {
        bootInterrupted = true;
    }
    return bootInterrupted;
}

// Boot credits: the project name alone in the blue area, then "Presented by"
// in the yellow band with the author sliding in underneath. The idle animation
// takes over as soon as the POST monitor starts waiting for a code.
void printCredits() {
    runtimeState.display()->printBootTitle("XPost32", CREDITS_TITLE_MS);
    if (bootInterrupted) {
        return;
    }
    runtimeState.display()->printBootAuthor("Presented by", "Alexminator", CREDITS_AUTHORS_MS);
    if (bootInterrupted) {
        return;
    }
    runtimeState.display()->printBootLines("a clone of", "Pico Durango Post", CREDITS_CLONE_MS);
}

// Idle animation shown on the panel while the first POST code of a session is
// awaited. It runs once and then holds its last frame (logo plus caption) until
// the console sends data, so the wait does not look like a dead display.
bool postAnimRunning = false;
// The animation finished and its last frame is being held: the panel is static,
// so it is time to start nudging it to avoid burning the OLED.
bool postAnimHolding = false;
uint8_t postAnimFrame = 0;
uint32_t postAnimNextMs = 0;

// A logo left in the same place for hours leaves a ghost on the panel, so once
// the animation has settled it is moved a couple of pixels every minute. The
// offsets only go down and to the sides: the art already sits at the top of the
// blue area, so moving it up would push it back into the yellow band. With
// POST_ANIM_Y_OFFSET the image inks y 16..56 and x 45..82, so +4 rows and +-2
// columns still fit the 128x64 panel.
constexpr uint32_t ANTI_BURN_IN_DELAY_MS = 120000;
constexpr uint32_t ANTI_BURN_IN_STEP_MS = 60000;
constexpr int8_t BURN_IN_OFFSETS[4][2] = {{0, 0}, {2, 2}, {0, 4}, {-2, 2}};
uint8_t burnInPhase = 0;

// The desktop monitor app identifies itself right after opening the port: it
// sends CTRL+C, then "version", "config" and finally "post"
// (XboxPostcodeMonitor, SerialService.ConnectAsync). That version request is the
// earliest sign a monitor is attached and the console is about to be woken up,
// so the idle logo steps aside for the steps the operator still has to follow.
bool appGuideActive = false;
// The guide is a full-panel composition and drawing it from the connect path
// would delay the '@end' the app is waiting for, so it is painted once from the
// monitor loop instead.
bool appGuideDrawn = false;
// Whether a code has arrived in this monitor session; the app uses it to tell
// "waiting for the console" from "console is sending" without parsing the log.
bool monitorSawCode = false;

// The console model is picked in the app before pressing Connect, so the steps
// start from an open port: power the console and read the codes.
void showAppGuide() {
    runtimeState.display()->printAppGuide("APP CONECTADA",
                                          "1 Enciende la Xbox",
                                          "2 Reinicia la consola",
                                          "3 Mira la app");
}

// The idle logo alone does not explain why no codes arrive, so once the animation
// has settled the band starts scrolling the instructions: one message enters from
// the right, leaves on the left, and the other one follows after a short pause, over
// and over until the first POST code arrives.
constexpr uint32_t IDLE_HINT_DELAY_MS = 5000;
constexpr uint32_t IDLE_HINT_GAP_MS = 5000;
constexpr uint16_t MARQUEE_STEP_MS = 60;
constexpr int16_t MARQUEE_STEP_PX = 2;
// One message per way of using the board: with the PC application, or standalone with
// only the panel. They alternate, so each pass stays at 12-17 s instead of the ~30 s a
// single combined sentence took, and it scrolls at 33 px/s to stay readable.
constexpr const char *IDLE_HINTS[] = {
    "Con la aplicacion abierta y conectado al PC: elige puerto, modelo de Xbox y presiona "
    "conectar",
    "Sin conexion al PC: enciende la Xbox One y los codigos apareceran aqui",
};
constexpr uint8_t IDLE_HINT_COUNT = sizeof(IDLE_HINTS) / sizeof(IDLE_HINTS[0]);

enum IdleHintPhase : uint8_t {
    HINT_WAITING,  // pause before a pass starts
    HINT_SCROLLING,
    HINT_GAP,      // pause after the text left the panel
};

IdleHintPhase idleHintPhase = HINT_WAITING;
uint8_t idleHintIndex = 0;  // which of IDLE_HINTS the next pass shows
uint32_t idleHintNextMs = 0;
int16_t marqueeX = 0;
int16_t marqueeWidth = 0;

void serviceIdleHint() {
    if (!postAnimHolding) {
        return;
    }

    const uint32_t now = millis();
    if ((int32_t)(now - idleHintNextMs) < 0) {
        return;
    }

    Display *display = runtimeState.display();
    switch (idleHintPhase) {
        case HINT_WAITING:
            marqueeWidth = display->bandTextWidth(IDLE_HINTS[idleHintIndex]);
            marqueeX = (int16_t)display->getDisplayWidth();
            idleHintPhase = HINT_SCROLLING;
            idleHintNextMs = now;
            break;

        case HINT_SCROLLING:
            display->drawBandMarquee(IDLE_HINTS[idleHintIndex], marqueeX);
            // One pixel past the text width: the last glyph is fully off the
            // panel here, so the band is left clean instead of keeping a sliver
            // of the final letter for the whole pause.
            if (marqueeX <= -marqueeWidth - 1) {
                idleHintPhase = HINT_GAP;
                idleHintNextMs = now + IDLE_HINT_GAP_MS;
            } else {
                marqueeX = (int16_t)(marqueeX - MARQUEE_STEP_PX);
                idleHintNextMs = now + MARQUEE_STEP_MS;
            }
            break;

        case HINT_GAP:
            // The message that just left is done: the other way of using the board
            // gets the next pass.
            idleHintIndex = (uint8_t)((idleHintIndex + 1) % IDLE_HINT_COUNT);
            idleHintPhase = HINT_WAITING;
            idleHintNextMs = now;
            break;
    }
}
// Bitmap currently on the panel (nullptr = blank), so frames that share an
// image cost no refresh at all.
const uint8_t *postAnimShown = nullptr;

void startPostAnim() {
    postAnimRunning = true;
    postAnimHolding = false;
    idleHintPhase = HINT_WAITING;
    burnInPhase = 0;
    postAnimFrame = 0;
    postAnimNextMs = millis();
    postAnimShown = nullptr; // the caller just cleared the panel
}

void serviceBurnInShift() {
    if (!postAnimHolding) {
        return;
    }

    const uint32_t now = millis();
    if ((int32_t)(now - postAnimNextMs) < 0) {
        return;
    }

    burnInPhase = (uint8_t)((burnInPhase + 1) % 4);
    const PostAnimFrame &frame = postAnimFrames[POST_ANIM_FRAME_COUNT - 1];
    Display *display = runtimeState.display();

    // Redraw from scratch at the new offset: the partial-update diff in push()
    // then sends only the strip that actually moved.
    display->clear();
    if (frame.rows > 0) {
        display->drawXbm(BURN_IN_OFFSETS[burnInPhase][0],
                         (int16_t)frame.y + POST_ANIM_Y_OFFSET + BURN_IN_OFFSETS[burnInPhase][1],
                         POST_ANIM_WIDTH, frame.rows, frame.data);
    }
    display->flush();
    if (idleHintPhase == HINT_SCROLLING) {
        // The redraw above cleared the band, so put the marquee back.
        display->drawBandMarquee(IDLE_HINTS[idleHintIndex], marqueeX);
    }
    postAnimShown = nullptr;
    postAnimNextMs = now + ANTI_BURN_IN_STEP_MS;
}

void servicePostAnim() {
    if (!postAnimRunning) {
        return;
    }

    const uint32_t now = millis();
    // Millis wraps after ~49 days; the signed difference keeps the timing
    // correct across the wrap.
    if ((int32_t)(now - postAnimNextMs) < 0) {
        return;
    }

    const PostAnimFrame &frame = postAnimFrames[postAnimFrame];
    // Several source frames reuse one bitmap: redrawing an identical image is
    // pure I2C traffic (a full refresh is slow on the bit-banged builds).
    if (frame.data != postAnimShown) {
        Display *display = runtimeState.display();
        // Each frame is a whole-canvas composition (the sprite moves and the
        // text appears/disappears), so the buffer is cleared instead of
        // assuming the new frame paints over everything the previous one did.
        display->clear();
        if (frame.rows > 0) {
            display->drawXbm(0, (int16_t)frame.y + POST_ANIM_Y_OFFSET,
                             POST_ANIM_WIDTH, frame.rows, frame.data);
        }
        display->flush();
        postAnimShown = frame.data;
    }

    postAnimFrame = (uint8_t)(postAnimFrame + 1);
    if (postAnimFrame >= POST_ANIM_FRAME_COUNT) {
        // One pass only: the last frame stays on the panel until the first POST
        // code clears it, and from here on it is only nudged to spare the panel.
        postAnimRunning = false;
        postAnimHolding = true;
        idleHintNextMs = now + IDLE_HINT_DELAY_MS;
        postAnimNextMs = now + ANTI_BURN_IN_DELAY_MS;
        return;
    }
    postAnimNextMs = now + POST_ANIM_FRAME_MS;
}

void printHelp() {
    Serial.println("DurangoPOST (ESP32) - by XboxOneResearch\r\n");
    Serial.println("Website: https://xboxresearch.com");
    Serial.println("Errorcode DB: https://errors.xboxresearch.com");
    Serial.println("Source: https://github.com/XboxOneResearch/PicoDurangoPOST");
    Serial.println("Serial monitor: https://github.com/xboxoneresearch/XboxPostcodeMonitor");
    Serial.println("\r\nAvailable commands:");
    Serial.println("  post    - Start POST code monitoring");
    // Modifiers for POST monitor
    Serial.println("\r\nPOST modifiers:");
    Serial.println("  ts      - Toggle showing timestamps");
    Serial.println("  colors  - Print colors over serial");
    Serial.println("  rotate  - Rotate display");
    Serial.println("  mirror  - Mirror display");
    Serial.println("\r\nConfig:");
    Serial.println("  config  - Show config");
    Serial.println("  save    - Save config");
    Serial.println("\r\nI2C:");
    Serial.println("  i2c0 <sda> <scl> - Change I2C0 (Xbox bus) pins (use 'save' to persist)");
    Serial.println("\r\nGeneral:");
    Serial.println("  version - Show firmware version");
    Serial.println("  bootsel - Restart (use esptool/DTR-RTS auto-reset to flash)");
    Serial.println("  help    - Show this help message");
    Serial.println("  CTRL+C  - Exit current mode and return to REPL");
    Serial.println("\r\nMonitor app (protocol v2):");
    Serial.println("  hello           - Identity block (@proto/@fw/@chip/@mac/@boot/@rst/@end)");
    Serial.println("  ping            - @pong <boot> <uptimeMs> <phase>, also while monitoring");
    Serial.println("  state           - @state boot|repl|monitor|command");
    Serial.println("  get cfg         - Machine-readable config block");
    Serial.println("  set cfg ts=1    - Set absolute values (mirror, portrait, ts, colors)");
    Serial.println("  bye             - End the session and return to the logo");
}

/* Machine-readable session (serial protocol v2)
 *
 * Every line here is additive: the legacy output ('FW:', 'Notice:', the POST
 * format) keeps its exact bytes, so XboxPostcodeMonitor and anything parsing the
 * log are unaffected. A session only becomes v2 after 'hello', which is also the
 * only way a human terminal ever sees an '@' line.
 */

void printCfgMachine() {
    Serial.printf("@cfg mirror=%u portrait=%u ts=%u colors=%u sda=%u scl=%u\r\n",
                  cfg.isDisplayMirrored() ? 1 : 0,
                  cfg.isRotationPortrait() ? 1 : 0,
                  cfg.isPostPrintTimestamps() ? 1 : 0,
                  cfg.isSerialPrintColors() ? 1 : 0,
                  cfg.getXboxSdaPin(),
                  cfg.getXboxSclPin());
}

// What the firmware is doing right now, for the app's board card. 'boot' is the
// splash/credits; 'monitor' means the POST loop owns the port (codes may or may
// not be arriving - the app knows that from the log itself); 'command' is a
// one-shot REPL action still running.
const char *currentPhaseName() {
    if (!bootFinished) {
        return "boot";
    }

    switch (runtimeState.getCurrentState()) {
        case STATE_POST_MONITOR:
            return "monitor";
        case STATE_REPL:
        case STATE_RETURN_TO_REPL:
            return "repl";
        default:
            return "command";
    }
}

// Finer grain for the app's "what is it doing" line. 'monitor' alone cannot tell
// a wait animation from a console that is already streaming codes, and that is
// the difference the operator wants to see while nothing shows up in the log.
const char *currentPhaseDetail() {
    if (!bootFinished) {
        return "splash";
    }

    switch (runtimeState.getCurrentState()) {
        case STATE_POST_MONITOR:
            if (appGuideActive) {
                return "guide";
            }
            if (monitorSawCode) {
                return "codes";
            }
            if (postAnimRunning) {
                return "anim";
            }
            if (postAnimHolding) {
                return "idle";
            }
            return "wait";
        case STATE_REPL:
        case STATE_RETURN_TO_REPL:
            return "prompt";
        default:
            return "work";
    }
}

// One round trip that answers everything the app asks for at connect: firmware,
// board identity and configuration. The '@end' sentinel is the fix for the old
// contract, where the app had to guess that 'config' had finished printing.
void printHello() {
    char mac[18];
    platformMacString(mac, sizeof(mac));

    Serial.println("@proto 2");
    Serial.println("@dev xpost32");
    Serial.printf("@fw %s\r\n", FW_VERSION);
    Serial.printf("@build %lu\r\n", (unsigned long)BUILD_DATE);
    // Chip revision is encoded as major*100 + minor, so 4 on a C3 is r0.4.
    Serial.printf("@chip %s r%u.%u %ucore\r\n",
                  ESP.getChipModel(),
                  ESP.getChipRevision() / 100,
                  ESP.getChipRevision() % 100,
                  ESP.getChipCores());
    Serial.printf("@mac %s\r\n", mac);
    Serial.printf("@boot %lu\r\n", (unsigned long)deviceBootCounter);
    Serial.printf("@rst %s\r\n", platformResetReasonName());
    Serial.printf("@state %s %s\r\n", currentPhaseName(), currentPhaseDetail());
    Serial.printf("@uptime %lu\r\n", (unsigned long)millis());
#if DISPLAY_USES_SW_I2C
    Serial.printf("@display ssd1306 %ux%u present=%u ackfail=%lu\r\n",
                  runtimeState.display()->getDisplayWidth(),
                  runtimeState.display()->getDisplayHeight(),
                  displayPresent ? 1 : 0,
                  (unsigned long)displaySwI2cNackCount());
#else
    Serial.printf("@display ssd1306 %ux%u present=%u\r\n",
                  runtimeState.display()->getDisplayWidth(),
                  runtimeState.display()->getDisplayHeight(),
                  displayPresent ? 1 : 0);
#endif
    Serial.printf("@queue dropped=%lu\r\n",
                  (unsigned long)runtimeState.getTotalDroppedCodeCount());
    printCfgMachine();
    Serial.println("@end");

    proto2Active = true;
}

enum CfgKey : uint8_t { CFG_KEY_MIRROR, CFG_KEY_PORTRAIT, CFG_KEY_TS, CFG_KEY_COLORS };

// Absolute setters, unlike the legacy toggles: retrying a 'set cfg' line cannot
// flip the setting back, which is what made the app stop sending 'colors'.
// Parsed in two passes so an unknown key leaves the config untouched instead of
// half-applied.
bool applyCfgSet(const char *args) {
    constexpr uint8_t MAX_TOKENS = 8;
    CfgKey keys[MAX_TOKENS];
    bool values[MAX_TOKENS];
    uint8_t count = 0;

    char buf[REPL_BUFFER_SIZE];
    strncpy(buf, args, sizeof(buf) - 1);
    buf[sizeof(buf) - 1] = '\0';

    for (char *tok = strtok(buf, " "); tok != nullptr; tok = strtok(nullptr, " ")) {
        if (count >= MAX_TOKENS) {
            return false;
        }

        char *eq = strchr(tok, '=');
        if (eq == nullptr) {
            return false;
        }
        *eq = '\0';

        const char *key = tok;
        const char *value = eq + 1;
        if (strcmp(key, "mirror") == 0) {
            keys[count] = CFG_KEY_MIRROR;
        } else if (strcmp(key, "portrait") == 0) {
            keys[count] = CFG_KEY_PORTRAIT;
        } else if (strcmp(key, "ts") == 0) {
            keys[count] = CFG_KEY_TS;
        } else if (strcmp(key, "colors") == 0) {
            keys[count] = CFG_KEY_COLORS;
        } else {
            return false;
        }

        if (strcmp(value, "1") == 0) {
            values[count] = true;
        } else if (strcmp(value, "0") == 0) {
            values[count] = false;
        } else {
            return false;
        }
        count++;
    }

    if (count == 0) {
        return false;
    }

    for (uint8_t i = 0; i < count; i++) {
        switch (keys[i]) {
            case CFG_KEY_MIRROR:
                cfg.setDisplayMirrored(values[i]);
                runtimeState.display()->setMirroring(values[i]);
                break;
            case CFG_KEY_PORTRAIT:
                cfg.setRotationPortrait(values[i]);
                runtimeState.display()->setRotation(
                    values[i] ? DISPLAY_PORTRAIT : DISPLAY_LANDSCAPE);
                break;
            case CFG_KEY_TS:
                cfg.setPostPrintTimestamps(values[i]);
                break;
            case CFG_KEY_COLORS:
                cfg.setSerialPrintColors(values[i]);
                break;
        }
    }
    return true;
}

// Shared by the REPL and the monitor. Returns true when the line was consumed,
// so the caller does not fall through to "Unknown command".
bool executeMachineCommand() {
    if (strcmp(inputBuffer, "hello") == 0) {
        printHello();
        // A v2 host is a monitor app by definition (the REPL never sends hello),
        // and it is the earliest sign of a session now that the app handshakes
        // with 'hello' instead of 'version'. The guide itself is drawn by the
        // monitor, not here: see appGuideDrawn.
        appGuideActive = true;
        appGuideDrawn = false;
        return true;
    }
    if (strcmp(inputBuffer, "proto 2") == 0) {
        proto2Active = true;
        Serial.println("@ok proto 2");
        return true;
    }
    if (strcmp(inputBuffer, "ping") == 0) {
        // The phase rides along with the heartbeat: the app then knows the board
        // is alive *and* what it is doing without a second command.
        Serial.printf("@pong %lu %lu %s %s\r\n",
                      (unsigned long)deviceBootCounter, (unsigned long)millis(),
                      currentPhaseName(), currentPhaseDetail());
        return true;
    }
    if (strcmp(inputBuffer, "state") == 0) {
        Serial.printf("@state %s %s\r\n", currentPhaseName(), currentPhaseDetail());
        Serial.println("@end");
        return true;
    }
    if (strcmp(inputBuffer, "bye") == 0) {
        Serial.println("@ok bye");
        proto2Active = false;
        appGuideActive = false;
        appGuideDrawn = false;
        if (runtimeState.getCurrentState() == STATE_POST_MONITOR) {
            // Re-enter the monitor from scratch (panel cleared, logo replayed)
            // instead of leaving the last POST code frozen on the glass.
            postMonitorRunning = false;
            runtimeState.setCurrentState(STATE_POST_MONITOR);
        } else {
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
        }
        return true;
    }
    if (strcmp(inputBuffer, "get cfg") == 0) {
        printCfgMachine();
        Serial.println("@end");
        return true;
    }
    if (strncmp(inputBuffer, "set cfg ", 8) == 0) {
        if (applyCfgSet(inputBuffer + 8)) {
            Serial.println("@ok set");
            printCfgMachine();
            Serial.println("@end");
        } else {
            Serial.println("!err bad_args set cfg");
        }
        return true;
    }
    return false;
}

void trimReplBuffer() {
    char *start = inputBuffer;
    while (*start == ' ') {
        start++;
    }

    size_t len = strlen(start);
    while (len > 0 && start[len - 1] == ' ') {
        start[--len] = '\0';
    }

    if (start != inputBuffer) {
        memmove(inputBuffer, start, len + 1);
    }
    inputLen = (uint8_t)len;
}

void executeReplCommand() {
    trimReplBuffer();
    if (inputBuffer[0] == '\0') {
        return;
    }

    // Protocol v2 lines are checked first: they are exact whole-line matches, so
    // they cannot shadow a legacy command.
    if (executeMachineCommand()) {
        inputLen = 0;
        inputBuffer[0] = '\0';
        return;
    }

    if (strcmp(inputBuffer, "post") == 0) {
        runtimeState.setCurrentState(STATE_POST_MONITOR);
    } else if (strcmp(inputBuffer, "rotate") == 0) {
        runtimeState.setCurrentState(STATE_DISPLAY_ROTATE);
    } else if (strcmp(inputBuffer, "mirror") == 0) {
        runtimeState.setCurrentState(STATE_DISPLAY_MIRROR);
    } else if (strcmp(inputBuffer, "colors") == 0) {
        runtimeState.setCurrentState(STATE_TOGGLE_COLORS);
    } else if (strcmp(inputBuffer, "ts") == 0) {
        runtimeState.setCurrentState(STATE_TOGGLE_TIMESTAMP);
    } else if (strcmp(inputBuffer, "config") == 0) {
        runtimeState.setCurrentState(STATE_CONFIG_SHOW);
    } else if (strcmp(inputBuffer, "save") == 0) {
        runtimeState.setCurrentState(STATE_CONFIG_SAVE);
    } else if (strcmp(inputBuffer, "version") == 0) {
        runtimeState.setCurrentState(STATE_PRINT_VERSION);
    } else if (strcmp(inputBuffer, "help") == 0) {
        runtimeState.setCurrentState(STATE_PRINT_HELP);
    } else if (strcmp(inputBuffer, "bootsel") == 0) {
        runtimeState.setCurrentState(STATE_BOOTSEL);
    } else if (strncmp(inputBuffer, "i2c0", 4) == 0) {
        // Parse as int first: toInt() on "300" wraps to 44 via uint8_t and
        // would silently configure an unrelated pin.
        int sdaPin = -1;
        int sclPin = -1;
        if (sscanf(inputBuffer + 4, "%d %d", &sdaPin, &sclPin) != 2
            || sdaPin < 0 || sdaPin > 255 || sclPin < 0 || sclPin > 255) {
            Serial.println("Usage: i2c0 <sda_pin> <scl_pin>  (pins 0-255)");
        } else {
            pendingI2C0Sda = (uint8_t)sdaPin;
            pendingI2C0Scl = (uint8_t)sclPin;
            runtimeState.setCurrentState(STATE_SET_I2C0_PINS);
        }
    } else {
        Serial.println("Unknown command. Type 'help' for available commands.");
    }

    inputLen = 0;
    inputBuffer[0] = '\0';
}

void handleRepl() {
    if (!Serial.available()) {
        return;
    }

    char c = Serial.read();

    // The monitor app starts every connect with CTRL+C, so that is where a new
    // session begins: the previous session's guide no longer applies. It also
    // reads the port without waiting for an answer, so the prompt is printed
    // right here instead of only after the next command line.
    if (c == CTRL_C) {
        appGuideActive = false;
        appGuideDrawn = false;
        Serial.print(">> ");
        return;
    }

    // Swallow the LF half of a CRLF sequence.
    if (c == '\n' && lastReplChar == '\r') {
        lastReplChar = c;
        return;
    }
    lastReplChar = c;

    if (c == '\b' || c == 0x7F) {
        if (inputLen > 0) {
            inputBuffer[--inputLen] = '\0';
            Serial.print("\b \b");
        }
        return;
    }

    // Letters for command names, digits + space for "i2c0 <sda> <scl>"-style args,
    // and the punctuation 'set cfg key=value' needs (the echo has to match what
    // was typed, otherwise the app's raw log shows a command that never existed).
    if (isalnum((unsigned char)c) || c == ' ' || c == '=' || c == '-' || c == '_'
        || c == '.' || c == ':') {
        if (inputLen < REPL_BUFFER_SIZE - 1) {
            inputBuffer[inputLen++] = c;
            inputBuffer[inputLen] = '\0';
            Serial.write(c); // echo
        }
        return;
    }

    if (c == '\n' || c == '\r') {
        Serial.println("");
        executeReplCommand();
        // Commands that change state print the prompt themselves once the new
        // state returns to the REPL; printing here too would duplicate it.
        if (runtimeState.getCurrentState() == STATE_REPL) {
            Serial.print(">> ");
        }
    }
}

// Defined with the receiver glue further down; the monitor has to reset the
// timestamp from here.
inline bool sendToReceiver(uint32_t msg);

// While not in the REPL: the legacy single-char shortcuts when no app owns the
// port, or line-based v2 commands once it does. Reading a byte at a time here is
// also what lets a CTRL+C land within one loop iteration and leave the monitor.
void handleMonitorInput() {
    while (Serial.available()) {
        const int ch = Serial.read();

        if (ch == CTRL_C) {
            appGuideActive = false;
            appGuideDrawn = false;
            proto2Active = false;
            inputLen = 0;
            inputBuffer[0] = '\0';
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            return;
        }

        if (!proto2Active) {
            switch (ch) {
                case 'r':
                    sendToReceiver(RESET_TIMESTAMP);
                    Serial.println("Resetting timestamp");
                    break;
                case 'l':
                    runtimeState.setCurrentState(STATE_LAST_CODES);
                    break;
                default:
                    break;
            }
            continue;
        }

        if (ch == '\r' || ch == '\n') {
            if (inputLen > 0) {
                inputBuffer[inputLen] = '\0';
                trimReplBuffer();
                if (inputBuffer[0] != '\0' && !executeMachineCommand()) {
                    Serial.println("!err unknown_command");
                }
                inputLen = 0;
                inputBuffer[0] = '\0';
            }
            continue;  // the LF of a CRLF is an empty line, not a new command
        }

        // Letters, digits and the punctuation of "set cfg key=value"; anything
        // else (stray echo, escape sequences) is ignored instead of being
        // executed by accident mid-session.
        if ((isalnum((unsigned char)ch) || ch == ' ' || ch == '=' || ch == '-' || ch == '_'
             || ch == '.' || ch == ':')
            && inputLen < REPL_BUFFER_SIZE - 1) {
            inputBuffer[inputLen++] = (char)ch;
        }
    }
}

void printCode(uint64_t code, CodeFlavor flavor, uint64_t timestamp) {
    const char *flavor_str = getStringForCodeFlavor(flavor);
    runtimeState.display()->printCode(code, flavor_str);

    // Color is only printed if `printColors` is set
    PRINT_COLOR(COLOR_FLAVOR, Serial.print(flavor_str));
    PRINT_COLOR(COLOR_CODE, Serial.printf(": 0x%llx", (unsigned long long)code));

    uint64_t delta = runtimeState.nextPrintedTimestampDelta(timestamp);

    if (cfg.isPostPrintTimestamps()) {
        Serial.print(" (");
        PRINT_COLOR(COLOR_TIMESTAMP, Serial.printf("+%.3f", (double)delta / 1000.0));
        Serial.print(" mS");
        Serial.print(")");
    }

    Serial.println();
}

/* RECEIVER TASK START (core 0) */

void receiveI2cData(int howMany) {
    uint8_t recvd_byte = 0;
    int reg = -1;

    while (Wire.available()) {
        recvd_byte = Wire.read();
        if (reg == -1 || reg == FactoryReserved || reg >= MAX6958_REGISTER_SIZE) {
            // First byte of a packet is the CMD / target register address
            // NOTE: Register Configuration (0x04) is always sent alone
            // If we are at Register FactoryReserved (0x05), we read the register/command again, as it will be the start of a new packet
            // Anything outside the MAX6958 register map also starts a new packet
            reg = recvd_byte;
        } else {
            runtimeState.setRegister(reg, recvd_byte);
            if (reg >= Digit0 && reg <= Digit3) {
                runtimeState.addDigitCode(reg - Digit0, recvd_byte);
            } else if (reg == Segments) {
                runtimeState.commitSegmentCode(recvd_byte);
            }
            // After each byte the target register address is automatically incremented
            // This allow communication to be more dense
            // See: MAX6958 Datasheet, page 9 -> Command Address Autoincrementing
            reg++;
        }
    }
}

void initXboxWire(uint8_t sdaPin, uint8_t sclPin) {
    // Slave mode: the console drives the clock, the baud rate arg only applies
    // to master transfers.
    Wire.begin(MAX6958_ADDRESS, sdaPin, sclPin, 400000);
    Wire.onReceive(receiveI2cData);
}

void setupReceiver() {
    initXboxWire(runtimeState.getXboxSdaPin(), runtimeState.getXboxSclPin());
}

void loopReceiver() {
    // Handle everything the loop task queued while we were busy
    uint32_t msg = 0;
    while (msgToReceiver.pop(&msg)) {
        uint8_t msgType = msg & 0xFF;
        switch (msgType) {
            case RESET_TIMESTAMP:
                // Only touch state this task owns; the queue and the printed
                // timestamp delta belong to the loop task.
                runtimeState.resetCodeAccumulator();
                break;
            case SET_I2C0_PINS: {
                // Decode packed pins from message value
                uint8_t sda = (msg >> 8) & 0xFF;
                uint8_t scl = (msg >> 16) & 0xFF;
                // Stop I2C slave handler
                Wire.end();
                // Set new pin mapping
                initXboxWire(sda, scl);
                // Restart I2C slave handler
                runtimeState.setXboxI2CPins(sda, scl);
                break;
            }
        }
    }
}

/* RECEIVER TASK END */

/* LOOP TASK START (core 1 when the target has one) */

inline bool sendToReceiver(uint32_t msg) {
    return msgToReceiver.push(msg);
}

void setup() {
#if WAIT_FOR_SERIAL
    // Wait for serial to be connected
    // before continuing with setup
    while (!Serial) {
        delay(10);
    }
#endif
    Serial.begin(SERIAL_BAUD);
    if (!cfg.begin()) {
        Serial.println("Failed to load config, using defaults");
    }

    // Restore persisted I2C0 (Xbox bus) pins, if they differ from the
    // compile-time defaults setupReceiver() starts with. Going through the same
    // cross-task message the REPL "i2c0" command uses means this works
    // regardless of whether the receiver task has started yet - the message
    // just waits in the mailbox until loopReceiver() picks it up. Skipping
    // the no-op case avoids tearing down the freshly started slave (and the
    // first POST codes that may already be arriving on it).
    if (cfg.getXboxSdaPin() != runtimeState.getXboxSdaPin()
        || cfg.getXboxSclPin() != runtimeState.getXboxSclPin()) {
        sendToReceiver(packSetI2C0PinsMsg(cfg.getXboxSdaPin(), cfg.getXboxSclPin()));
    }

    deviceBootCounter = platformBootCount();

    displayPresent = runtimeState.begin();
    if (displayPresent) {
        Serial.printf("SSD1306 Display detected :) (I2C address 0x%02X, %ux%u)\r\n",
                      runtimeState.display()->getAddress(),
                      runtimeState.display()->getDisplayWidth(),
                      runtimeState.display()->getDisplayHeight());
        // Set display rotation
        runtimeState.display()->setRotation(
            cfg.isRotationPortrait()
            ? DISPLAY_PORTRAIT
            : DISPLAY_LANDSCAPE
        );
        runtimeState.display()->setMirroring(cfg.isDisplayMirrored());
    } else {
        Serial.println("No display detected :(");
    }

    // Start listening before the boot screens: they hold the panel for several
    // seconds, and codes that arrive during them used to be lost. They queue up
    // and are printed as soon as the monitor runs.
    platformStartReceiver();

    // A monitor app that connects during the boot screens used to get no answer
    // for ~10 s (and reported an error); let its bytes cut the sequence short.
    runtimeState.display()->setBootWaitHook(bootWaitInterrupt);
    printFwVersion(true);
    printCredits();
    runtimeState.display()->setBootWaitHook(nullptr);

    if (bootInterrupted) {
        // Hand the port over now: loop() answers the buffered connect sequence
        // (CTRL+C, version, config, post) instead of the app timing out. Nothing
        // is printed before the prompt - the monitor app reads the port once,
        // without waiting, and treats the last bytes it got as the prompt, so
        // every extra line ahead of ">> " is a chance to lose that race.
        runtimeState.setCurrentState(STATE_REPL);
        Serial.print(">> ");
    } else {
        // Boot diagnostics only when no host is listening: printing them after
        // the handoff prompt would make the app's reply read end in the wrong
        // place.
#if DISPLAY_USES_SW_I2C
        Serial.printf("Display bus ACK failures: %lu\r\n", (unsigned long)displaySwI2cNackCount());
#endif
        Serial.println("POST Reader I2C");
    }

    // From here on '@state' reports repl/monitor instead of boot.
    bootFinished = true;
}

void loop() {
    switch (runtimeState.getCurrentState()) {
        case STATE_RETURN_TO_REPL:
            postAnimRunning = false;
            postAnimHolding = false;
            // NOTE: appGuideActive is deliberately left alone here. 'version'
            // sets it and the state machine returns through this case on the way
            // to 'post', so clearing it here made the guide never appear; it is
            // dropped on the next CTRL+C instead.
            if (postMonitorRunning) {
                postMonitorRunning = false;
            }

            runtimeState.setCurrentState(STATE_REPL);
            Serial.print(">> ");  // REPL prompt after returning
            break;

        case STATE_REPL:
            handleRepl();
            break;

        case STATE_POST_MONITOR: {
            if (!postMonitorRunning) {
                postMonitorRunning = true;
                sendToReceiver(RESET_TIMESTAMP);
                runtimeState.clearPostCodeQueue();
                runtimeState.resetTimestamp();
                runtimeState.display()->clear();
                monitorSawCode = false;
                if (appGuideActive) {
                    // A monitor app is attached: keep its guide up rather than
                    // replaying the logo it just replaced.
                    showAppGuide();
                    appGuideDrawn = true;
                } else {
                    startPostAnim();
                }
                Serial.println("Entering POST monitoring mode. Press CTRL+C to exit.");
            }

            // Process all codes in the queue
            while (!runtimeState.isPostCodeQueueEmpty()) {
                if(runtimeState.popPostCode(&currentSegData)) {
                    // The console is alive: the wait is over, so the idle
                    // animation gives the panel back to the codes.
                    postAnimRunning = false;
                    postAnimHolding = false;
                    // The console is talking, so the "connect the app" steps are
                    // done: a later 'post' should get the logo back.
                    appGuideActive = false;
                    appGuideDrawn = false;
                    monitorSawCode = true;
                    printCode(currentSegData.code, currentSegData.flavor, currentSegData.timestamp);
                }
            }

            // A host can attach to a board that is already monitoring, in which
            // case the monitor-start block above does not run again. Paint the
            // guide here, once, so both paths behave the same.
            if (appGuideActive && !appGuideDrawn) {
                postAnimRunning = false;
                postAnimHolding = false;
                showAppGuide();
                appGuideDrawn = true;
            }

            servicePostAnim();
            serviceBurnInShift();
            serviceIdleHint();

            // Losing codes silently makes a diagnostic tool lie, so surface it.
            uint16_t dropped = runtimeState.takeDroppedCodeCount();
            if (dropped > 0) {
                Serial.printf("! %u POST code(s) dropped (buffer full)\r\n", dropped);
            }
            break;
        }
        case STATE_LAST_CODES:
            Serial.println("--- Last codes ---");
            Serial.printf("CPU: 0x%llx\r\n", (unsigned long long)runtimeState.getCachedCode(CODE_IDX_CPU));
            Serial.printf("SP : 0x%llx\r\n", (unsigned long long)runtimeState.getCachedCode(CODE_IDX_SP));
            Serial.printf("SMC: 0x%llx\r\n", (unsigned long long)runtimeState.getCachedCode(CODE_IDX_SMC));
            Serial.printf("OS : 0x%llx\r\n", (unsigned long long)runtimeState.getCachedCode(CODE_IDX_OS));
            Serial.println("------------------");
            runtimeState.setCurrentState(STATE_POST_MONITOR);
            break;
        case STATE_DISPLAY_ROTATE:
            runtimeState.display()->toggleRotation();
            cfg.toggleRotationPortrait();
            print("Notice", "Display rotated");
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            break;
        case STATE_DISPLAY_MIRROR:
            runtimeState.display()->toggleMirroring();
            cfg.toggleDisplayMirrored();
            print("Notice", "Display mirrored");
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            break;
        case STATE_TOGGLE_TIMESTAMP:
            cfg.togglePostPrintTimestamps();
            print("Notice", "Toggled timestamps");
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            break;
        case STATE_TOGGLE_COLORS:
            cfg.toggleSerialPrintColors();
            print("Notice", "Toggled printing colors");
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            break;
        case STATE_CONFIG_SHOW:
            print("Notice", "Showing config");
            Serial.printf("Display mirrored:       %s\r\n", cfg.isDisplayMirrored() ? "ON" : "OFF");
            Serial.printf("Disp rotation portrait: %s\r\n", cfg.isRotationPortrait() ? "ON" : "OFF");
            Serial.printf("Print timestamps:       %s\r\n", cfg.isPostPrintTimestamps() ? "ON" : "OFF");
            Serial.printf("Print colors:           %s\r\n", cfg.isSerialPrintColors() ? "ON" : "OFF");
            Serial.printf("I2C0 pins (Xbox bus):   SDA=%u SCL=%u\r\n", cfg.getXboxSdaPin(), cfg.getXboxSclPin());
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            break;
        case STATE_CONFIG_SAVE:
            if (cfg.save()) {
                print("Notice", "Saved config");
            } else {
                print("Error", "Failed to save config");
            }
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            break;
        case STATE_PRINT_VERSION:
            printFwVersionSerial();
            // See appGuideActive: the app only ever asks for the version as part
            // of its connect sequence. The guide is drawn later, when the
            // "post" that follows reaches the monitor: redrawing the panel here
            // would delay the "config" reply the app reads 100 ms later.
            appGuideActive = true;
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            break;
        case STATE_PRINT_HELP:
            printHelp();
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            break;
        case STATE_BOOTSEL:
            print("Notice", "Rebooting into bootloader mode...");
            delay(100);  // let the message flush over serial before we vanish
            rebootToBootloader();
            break;
        case STATE_SET_I2C0_PINS: {
            char msg[64];
            if (!isValidI2C0Pins(pendingI2C0Sda, pendingI2C0Scl)) {
                snprintf(msg, sizeof(msg), "SDA=%u SCL=%u is not a valid I2C0 pin pair", pendingI2C0Sda, pendingI2C0Scl);
                print("Error", msg);
            } else {
                sendToReceiver(packSetI2C0PinsMsg(pendingI2C0Sda, pendingI2C0Scl));
                cfg.setXboxI2CPins(pendingI2C0Sda, pendingI2C0Scl);
                snprintf(msg, sizeof(msg), "I2C0 pins set to SDA=%u SCL=%u (type 'save' to persist)", pendingI2C0Sda, pendingI2C0Scl);
                print("Notice", msg);
            }
            runtimeState.setCurrentState(STATE_RETURN_TO_REPL);
            break;
        }
    }

    // Outside the REPL: CTRL+C, the legacy r/l shortcuts, and the line-based
    // protocol commands while a monitor app owns the port.
    if (runtimeState.getCurrentState() != STATE_RETURN_TO_REPL
        && runtimeState.getCurrentState() != STATE_REPL) {
        handleMonitorInput();
    }
}

/* LOOP TASK END */

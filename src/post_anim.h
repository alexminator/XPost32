#pragma once

#include <Arduino.h>

// Idle animation played on the panel while the first POST code of a session is
// still being awaited. It is played once, not looped: the last frame (logo plus
// its caption) stays on screen until the console sends data.
//
// Each frame is a slice of the 128x64 canvas: 16 bytes per row (128 px, XBM
// order) for `rows` rows, drawn at canvas row `y`. The source frames have large
// blank margins, so storing the slice instead of the whole 1 kB frame keeps all
// 16 of them in a few kB of flash.
struct PostAnimFrame {
    uint8_t y;            // canvas row the slice starts at
    uint8_t rows;         // slice height, 0 for a blank frame
    const uint8_t *data;  // rows * POST_ANIM_WIDTH_BYTES, XBM packed
};

constexpr uint8_t POST_ANIM_WIDTH = 128;
constexpr uint8_t POST_ANIM_WIDTH_BYTES = POST_ANIM_WIDTH / 8;
constexpr uint8_t POST_ANIM_FRAME_COUNT = 16;
// Measured off the source GIF: slow enough to read the sprite, fast enough that
// the wait does not look frozen.
constexpr uint16_t POST_ANIM_FRAME_MS = 80;

extern const PostAnimFrame postAnimFrames[POST_ANIM_FRAME_COUNT];

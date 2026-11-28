#include "common.h"

RuntimeState::RuntimeState(Display &display) :
    _display(display)
{}

bool RuntimeState::begin() {
    return _display.begin();
}
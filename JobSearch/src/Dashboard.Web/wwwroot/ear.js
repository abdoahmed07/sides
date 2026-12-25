"use strict";

// Hands the sound from the microphone to jarvis.js, piece by piece.
registerProcessor("ear", class extends AudioWorkletProcessor {
  process([input]) {
    if (input[0]) this.port.postMessage(input[0].slice(0));
    return true;
  }
});

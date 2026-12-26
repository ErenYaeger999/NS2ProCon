//! No device I/O, OS clocks, callbacks, threads or global controller state.
#![deny(unsafe_op_in_unsafe_fn)]
mod ffi;
pub mod haptics;
pub mod input;
pub mod joy;
pub mod motion;
pub mod output;
pub mod pcm;
pub mod protocol;
pub mod stream;

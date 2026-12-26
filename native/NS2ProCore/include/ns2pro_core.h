#ifndef NS2PRO_CORE_H
#define NS2PRO_CORE_H
#include <stdint.h>
#include <stddef.h>
#ifdef __cplusplus
extern "C" {
#endif

/* ABI v2. Use native C alignment. Borrowed pointers are only valid during
 * each synchronous call. Pass initialized, aligned, non-overlapping objects.
 * Zero initialize each device's sequence and tracker, then set any valid bias.
 * Use one monotonic timebase per session, with hz ticks per second.
 * Byte writes return length (0 on failure). Other uint32_t results are
 * 1=success, 0=rejected unless specified. Always check the ABI before use. */
#define NS2P_ABI_VERSION 3
typedef struct { const uint8_t *ptr; size_t len; } ns2p_bytes;
typedef struct { uint8_t *ptr; size_t len; } ns2p_buffer;
typedef struct { double x,y; } ns2p_axis;
typedef struct { ns2p_axis center,maximum,minimum; } ns2p_cal;
typedef struct {
    ns2p_cal left,right;
    double deadzone;
    uint32_t layout,gl,gr;
} ns2p_config;
typedef struct {
    uint16_t buttons;
    uint8_t lt,rt;
    int16_t lx,ly,rx,ry;
} ns2p_pad;
typedef struct {
    ns2p_axis left,right,unfiltered_left,unfiltered_right;
    ns2p_pad pad;
    uint32_t nintendo;
    uint8_t right_buttons,left_buttons,extra,battery,charging,plugged;
} ns2p_input;
typedef struct { double x,y,z; } ns2p_vector;
typedef struct {
    uint32_t sequence,device_timestamp;
    double temperature;
    ns2p_vector gyro,accel;
} ns2p_reading;
typedef struct {
    ns2p_reading last;
    ns2p_vector bias,gyro,sum,squares,acceleration;
    int64_t received,started,stable;
    double progress;
    uint32_t count,active;
} ns2p_tracker;
typedef struct { int64_t observed_at; uint32_t counter; } ns2p_sequence;
typedef struct { double low,high; uint16_t low_code,high_code; } ns2p_sample;
typedef struct { ns2p_sample samples[3]; uint32_t extra; } ns2p_motor;
typedef struct { ns2p_motor left,right; } ns2p_frame;
/* Zero-initialize once per stream and clear on discontinuity. */
typedef struct { int8_t history[64][2]; uint32_t pending, stride, band[2]; } ns2p_pcm_state;

/* Modes 0 Pro, 1 Joy-Con 2 pair */
typedef struct {
    ns2p_axis stick;
    int64_t at;
    uint8_t buttons,shared,power,has_power;
} ns2p_half;
typedef struct { ns2p_half left,right; } ns2p_set;
uint32_t ns2p_discovery(ns2p_bytes data); /* PID only during SYNC, otherwise 0 */
uint8_t ns2p_report(uint32_t mode);
void ns2p_joy_reset(ns2p_set *state);
uint32_t ns2p_joy_ready(const ns2p_set *state,int64_t at,int64_t hz);
uint32_t ns2p_joy_submit(ns2p_set *state,uint8_t source,ns2p_bytes data,
                         int64_t at,int64_t hz,const ns2p_config *config,ns2p_input *out);
uint32_t ns2p_joy_rumble(ns2p_bytes packet,uint32_t left,ns2p_buffer out);

uint32_t ns2p_abi_version(void);
uint32_t ns2p_check_layout(const uint32_t sizes[14]);
static inline int ns2p_compatible(void) {
    const uint32_t sizes[] = {
        sizeof(ns2p_bytes),sizeof(ns2p_axis),sizeof(ns2p_cal),sizeof(ns2p_config),
        sizeof(ns2p_pad),sizeof(ns2p_input),sizeof(ns2p_vector),sizeof(ns2p_reading),
        sizeof(ns2p_tracker),sizeof(ns2p_sequence),sizeof(ns2p_motor),sizeof(ns2p_frame),sizeof(ns2p_set),
        sizeof(ns2p_pcm_state)
    };
    return ns2p_abi_version()==NS2P_ABI_VERSION && ns2p_check_layout(sizes);
}

/* -1 invalid, 0 discovery, 1 reconnect, 2 wake, 3 unknown */
int32_t ns2p_advertisement(ns2p_bytes data,uint64_t *target);
/* 0 read, 1 feature, 2 select, 3 start, 4 restore Joy-Con native report. Buffer holds 16 bytes. */
uint32_t ns2p_command(uint32_t kind,uint32_t argument,ns2p_buffer out);
uint32_t ns2p_slot(uint32_t index); /* left user, left factory, right user, right factory */
uint32_t ns2p_response(ns2p_bytes data,uint32_t address,ns2p_buffer out);
uint32_t ns2p_stick(ns2p_bytes data,ns2p_axis *out);
uint32_t ns2p_calibration(ns2p_bytes data,ns2p_cal *out);
uint32_t ns2p_normalize(const ns2p_axis *raw,const ns2p_cal *cal,double deadzone,ns2p_axis *out);
uint32_t ns2p_single_button(uint32_t raw); /* physical target ID */
uint32_t ns2p_preview(uint32_t id,uint32_t layout,ns2p_pad *out);
uint32_t ns2p_decode(ns2p_bytes data,uint32_t source,uint8_t last_power,const ns2p_config *config,ns2p_input *out); /* 0 Pro, 1 FD2 */

uint32_t ns2p_accept(ns2p_sequence *seq,ns2p_bytes data,int64_t at,int64_t now,int64_t hz);
uint32_t ns2p_action(uint32_t started,uint32_t receiving,uint32_t retried,double age); /* waiting, receiving, recover, stop */
uint32_t ns2p_fresh(int64_t at,int64_t now,int64_t hz);
uint32_t ns2p_valid_bias(const ns2p_vector *bias);
uint32_t ns2p_motion(ns2p_bytes data,uint32_t mode,ns2p_reading *out);
uint32_t ns2p_begin(ns2p_tracker *state,int64_t at,int64_t hz);
void ns2p_cancel(ns2p_tracker *state);
/* 0 reject, 1 sample, 2 moving, 3 progress, 4 unstable, 5 calibrated, 6 timeout */
uint32_t ns2p_submit(ns2p_tracker *state,ns2p_bytes data,int64_t at,int64_t hz,uint32_t mode);
uint32_t ns2p_output(uint32_t kind,uint32_t buttons,const ns2p_pad *pad,const ns2p_vector *gyro,
                     const ns2p_vector *accel,ns2p_buffer out); /* 0 Nintendo, 1 DualSense. Nullable vectors. */
uint32_t ns2p_xbox(uint8_t low,uint8_t high,ns2p_frame *out);
uint32_t ns2p_rumble(const ns2p_frame *frame,uint8_t sequence,double strength,ns2p_buffer out);
int32_t ns2p_feedback(ns2p_bytes data,ns2p_frame *out); /* -1 invalid, 0 LED only, 1 rumble */
/* One signed stereo block (32 pairs at 3 kHz). 0 = live, 1 = legacy 10 ms VPCM. */
uint32_t ns2p_pcm_stream(ns2p_pcm_state *state,ns2p_bytes block,uint32_t legacy,ns2p_frame *out);
int64_t ns2p_duration(uint32_t pattern); /* 100 ns ticks */
int64_t ns2p_step(uint32_t pattern,int64_t elapsed,ns2p_frame *out); /* ticks to next transition */
#ifdef __cplusplus
}
#endif
#endif

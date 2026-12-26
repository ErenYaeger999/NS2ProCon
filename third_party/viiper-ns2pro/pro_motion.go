package ns2pro

import (
	"encoding/binary"
	"math"
	"time"
)

// Report 0x09 carries the orientation at the end of the sampling interval.
// The host derives angular velocity from consecutive orientations. The raw
// 24-byte producer stream (and the raw 0x05 format) stay unchanged.
const (
	proReportIntervalMS = 4
	proMotionSize       = 30
	proSampleRate       = 800
	proTick             = time.Second / proSampleRate
	proTickMask         = 0xfff
	proInitialDelta     = proReportIntervalMS * proSampleRate / 1000
)

type proMotion struct {
	sampledAt time.Time
	tick      uint16
	delta     uint16
	pose      orientation
}

// Use the host's scalar-first quaternion convention internally. The initial
// orientation on the wire has its first (X) component set to one.
type orientation [4]float64

func (m proMotion) next(s InputState, now time.Time) proMotion {
	if m.sampledAt.IsZero() {
		m.pose = orientation{0, 1, 0, 0}
		m.sampledAt = now
		m.delta = proInitialDelta
	} else {
		// Carry the sub-tick remainder forward. Over five 4 ms reports
		// exactly 16 sensor ticks pass, irrespective of scheduler jitter.
		ticks := now.Sub(m.sampledAt) / proTick
		switch {
		case ticks <= 0:
			// An early poll cannot advance the sensor or publish a zero
			// divisor. A duplicate carries the prior sample number.
			return m
		case ticks > 15:
			// Never apply the latest rate retroactively over a USB stall.
			m.sampledAt = now
			m.delta = proInitialDelta
		default:
			m.sampledAt = m.sampledAt.Add(ticks * proTick)
			m.delta = uint16(ticks)
		}
	}
	m.tick = (m.tick + m.delta) & proTickMask
	if s.GyroX != 0 || s.GyroY != 0 || s.GyroZ != 0 {
		m.pose = m.pose.turn(s, m.delta)
	}
	return m
}

func (q orientation) turn(s InputState, ticks uint16) orientation {
	// Wire axes (X, Y, Z) correspond to (X, -Z, Y) in SDL. The USB
	// decoder returns (yaw, -roll, pitch) from current * inverse(last).
	// NS2ProCore converts 1 count to 0.07 degrees per second.
	const halfStep = 0.07 * math.Pi / (360 * proSampleRate)
	k := float64(ticks) * halfStep
	sr, cr := math.Sincos(-float64(s.GyroZ) * k)
	sp, cp := math.Sincos(-float64(s.GyroY) * k)
	sy, cy := math.Sincos(float64(s.GyroX) * k)
	w := cr*cp*cy + sr*sp*sy
	x := sr*cp*cy - cr*sp*sy
	y := cr*sp*cy + sr*cp*sy
	z := cr*cp*sy - sr*sp*cy
	r := orientation{
		w*q[0] - x*q[1] - y*q[2] - z*q[3],
		w*q[1] + x*q[0] + y*q[3] - z*q[2],
		w*q[2] - x*q[3] + y*q[0] + z*q[1],
		w*q[3] + x*q[2] - y*q[1] + z*q[0],
	}
	length := math.Sqrt(r[0]*r[0] + r[1]*r[1] + r[2]*r[2] + r[3]*r[3])
	for i := range r {
		r[i] /= length
	}
	return r
}

func (m proMotion) write(report []byte, s InputState) {
	// A GET_REPORT before the first interrupt is a preview, not an
	// additional sample. The caller already cleared the entire report.
	if m.delta == 0 {
		m.pose = orientation{0, 1, 0, 0}
		m.delta = proInitialDelta
	}
	report[15] = proMotionSize
	b := report[16 : 16+proMotionSize]
	binary.LittleEndian.PutUint16(b, m.tick|m.delta<<12)
	m.pose.pack(b[4:16])
	for i, count := range [...]int16{s.AccelX, s.AccelY, s.AccelZ} {
		// 4096 counts/g in 0x05, 2^28 counts/g in 0x09.
		binary.LittleEndian.PutUint32(b[16+4*i:], uint32(int32(count))<<16)
	}
}

func (q orientation) pack(dst []byte) {
	// On the wire X,Y,Z,W have indices 0..3. Omit the component with
	// greatest magnitude, then quantize the cyclic sequence of ratios
	// to unsigned 25-bit values. Dividing by the signed pivot encodes
	// q and -q identically, including at a change of hemisphere.
	pivot := 0
	for i := 1; i < len(q); i++ {
		if math.Abs(q[i]) > math.Abs(q[pivot]) {
			pivot = i
		}
	}
	const full = (1 << 25) - 1
	var ratios [3]uint32
	for i := range ratios {
		v := q[(pivot+1+i)%4] / q[pivot]
		ratios[i] = uint32(math.Round((1 + v) * (full / 2.0)))
	}
	// The three fields start at bit offsets 9, 40 and 71.
	dst[0] = byte((pivot + 3) % 4)
	binary.LittleEndian.PutUint32(dst[1:], ratios[0]<<1)
	binary.LittleEndian.PutUint32(dst[5:], ratios[1])
	binary.LittleEndian.PutUint32(dst[8:], ratios[1]>>24|ratios[2]<<7)
}

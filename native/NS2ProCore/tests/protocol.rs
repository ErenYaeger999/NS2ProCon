//! Shared vectors from the Windows and Android protocol tests. All I/O is synthetic.
use ns2pro_core::{
    haptics::*,
    input::*,
    motion::{self, Event, Tracker},
    output,
    protocol::*,
    stream::*,
};

fn config() -> Config {
    let center = Stick {
        x: 2048.0,
        y: 2048.0,
    };
    let range = Stick {
        x: 1500.0,
        y: 1500.0,
    };
    let cal = Calibration {
        center,
        maximum: range,
        minimum: range,
    };
    Config {
        left: cal,
        right: cal,
        deadzone: 0.06,
        ..Config::default()
    }
}

fn fd(sequence: u32, bits: u32) -> [u8; 63] {
    let mut data = [0; 63];
    data[..4].copy_from_slice(&sequence.to_le_bytes());
    data[4..8].copy_from_slice(&bits.to_le_bytes());
    data[10..16].copy_from_slice(&[0, 8, 128, 0, 8, 128]);
    for (at, value) in [(52, 4096i16), (54, 20), (56, -10), (58, 5)] {
        data[at..at + 2].copy_from_slice(&value.to_le_bytes());
    }
    data
}

#[test]
fn truncated_reports_are_rejected() {
    let data = fd(0, 0);
    for n in 0..60 {
        let bytes = &data[..n];
        assert_eq!(decode(bytes, Report::Pro, &config()).is_none(), n < 11);
        assert_eq!(
            decode(bytes, Report::Common { last_power: 0 }, &config()).is_none(),
            n < 16
        );
        assert!(motion::decode(bytes).is_none());
        assert_eq!(Stick::unpack(bytes).is_none(), n < 3);
    }
}

#[test]
fn discovery_and_calibration() {
    let mut adv = [1, 0, 3, 126, 5, 105, 32, 0, 1, 0, 0, 0, 0, 0, 0, 0, 15];
    for end in 0..17 {
        assert_eq!(advertisement(&adv[..end]), None);
    }
    assert_eq!(advertisement(&adv), Some((Advertisement::Discovery, 0)));
    adv[15] = 1;
    assert_eq!(
        advertisement(&adv),
        Some((Advertisement::Reconnect, 1 << 40))
    );
    adv[9] = 0x81;
    assert_eq!(advertisement(&adv).unwrap().0, Advertisement::WakeConsole);
    let mut packet = [0; 27];
    let addr = CALIBRATION_SLOTS[0];
    assert_eq!(Command::Read(addr).encode(&mut packet), Some(16));
    assert_eq!(
        packet[..16],
        [2, 145, 1, 4, 0, 8, 0, 0, 11, 126, 0, 0, 66, 192, 31, 0]
    );
    packet[1] = 1;
    packet[16..25].copy_from_slice(&[0, 8, 128, 0, 8, 128, 0, 8, 128]);
    assert!(calibration_response(&packet, addr + 1).is_none());
    assert_eq!(
        Calibration::parse(calibration_response(&packet, addr).unwrap())
            .unwrap()
            .center,
        config().left.center
    );
    assert!(Calibration::parse(&[255; 9]).is_none());
    for x in 0..=255 {
        assert_eq!(
            Command::Feature(x).encode(&mut packet).is_some(),
            matches!(x, 2 | 4 | 5)
        );
        assert_eq!(
            Command::Select(x).encode(&mut packet).is_some(),
            matches!(x, 5 | 9)
        );
    }
}

#[test]
fn recorded_sticks_and_power() {
    let data = [3, 16, 0, 0, 0, 0xd2, 0x77, 0x88, 0xba, 0x88, 0x82, 0x30];
    let mut cfg = config();
    cfg.left.center = Stick {
        x: 2002.0,
        y: 2183.0,
    };
    cfg.right.center = Stick {
        x: 2234.0,
        y: 2088.0,
    };
    let frame = decode(&data, Report::Pro, &cfg).unwrap();
    assert_eq!(frame.pad, Pad::default());
    assert_eq!(frame.battery, 40);
    assert_eq!(
        cfg.left.normalize(
            Stick {
                x: f64::NAN,
                y: 2183.0
            },
            0.0
        ),
        Stick::default()
    );
}

#[test]
fn both_layouts_and_every_target_match_between_pro_fd2_and_paddles() {
    let fd_bits = [3, 2, 1, 0, 22, 6, 23, 7, 9, 8, 11, 10, 17, 16, 19, 18];
    let raw_bits = [1, 0, 3, 2, 12, 4, 13, 5, 6, 14, 15, 7, 11, 8, 10, 9];
    let codes = [
        4096, 8192, 16384, 32768, 256, 512, 1024, 2048, 16, 32, 64, 128, 1, 2, 4, 8,
    ];
    for layout in 0..=1 {
        for i in 0..16 {
            let id = i as u32 + 1;
            let cfg = Config {
                layout,
                gl: id,
                gr: id,
                ..config()
            };
            let expected = codes[if layout == 1 && i < 4 { i ^ 1 } else { i }];
            for (source, raw) in [(fd_bits[i], raw_bits[i]), (25, 19), (24, 18)] {
                let mut data = [3, 23, 0, 0, 0, 0, 8, 128, 0, 8, 128];
                data[2..5].copy_from_slice(&(1u32 << raw).to_le_bytes()[..3]);
                let pro = decode(&data, Report::Pro, &cfg).unwrap();
                let common =
                    decode(&fd(1, 1 << source), Report::Common { last_power: 23 }, &cfg).unwrap();
                assert_eq!(pro, common);
                assert_eq!(pro.nintendo, 1 << raw_bits[i]);
                let keys = pro.pad.buttons
                    | u16::from(pro.pad.lt > 0) << 10
                    | u16::from(pro.pad.rt > 0) << 11;
                assert_eq!(keys, expected);
                assert_eq!(preview(id, layout), pro.pad);
                assert_eq!(single_button(pro.nintendo), id);
            }
        }
    }
}

#[test]
fn conflicting_paddles_do_not_erase_other_keys() {
    let cfg = Config {
        gl: 13,
        gr: 14,
        ..config()
    };
    let bytes = fd(1, (1 << 25) | (1 << 24) | (1 << 3) | (1 << 14));
    let report = Report::Common { last_power: 0 };
    assert_eq!(decode(&bytes, report, &cfg).unwrap().nintendo, 0x100002);
    assert_eq!(
        decode(&bytes, Report::Common { last_power: 0 }, &config())
            .unwrap()
            .nintendo,
        0x1c0002
    );
}

#[test]
fn genuine_gap_resets_sequence_duplicates_do_not() {
    let mut seq = Sequence::default();
    assert!(seq.accept(&fd(u32::MAX, 0), 1, 1, 1000));
    assert!(seq.accept(&fd(0, 0), 2, 2, 1000));
    for at in [100, 200, 300, 400] {
        assert!(!seq.accept(&fd(0, 0), at, at, 1000));
    }
    assert!(!seq.accept(&fd(0x80000000, 0), 401, 401, 1000));
    assert!(!seq.accept(&fd(1, 0), 402, 523, 1000));
    assert!(seq.accept(&fd(0, 0), 522, 522, 1000));
    assert_eq!(next_action(true, false, false, 3.0), Action::Recover);
    assert_eq!(next_action(true, false, true, 6.0), Action::Stop);
}

#[test]
fn stationary_bias_and_interruption() {
    let mut t = Tracker::default();
    assert_eq!(t.submit(&[0; 63], 1, 1000), Event::Rejected);
    assert_eq!(t.submit(&fd(0, 0), 1, 1000), Event::Sample);
    assert!(t.begin(1, 1000));
    for i in 1..=135 {
        let event = t.submit(&fd(i, 0), 1 + i64::from(i) * 15, 1000);
        assert_eq!(
            event,
            if i < 135 {
                Event::Progress
            } else {
                Event::Completed
            }
        );
    }
    assert!((t.bias.x - 1.4).abs() < 1e-8 && t.gyro.x.abs() < 1e-8);
    assert!(t.begin(2026, 1000));
    assert_eq!(t.submit(&fd(0, 0), 15000, 1000), Event::Timeout);
    assert!(t.gyro.x.abs() < 1e-8);
    assert!(!t.begin(15121, 1000));
    let wire = output::nintendo(u32::MAX, &Pad::default(), t.last.gyro, t.last.accel);
    assert_eq!(&wire[12..], &fd(0, 0)[48..60]);
}

#[test]
fn android_rumble_vectors_and_hd_roundtrip() {
    let frame = Frame {
        left: Motor::bands(1.0, 0.5),
        right: Motor::default(),
    };
    let bytes = frame.encode(47, 1.0);
    assert_eq!((bytes[1], bytes[17]), (95, 95));
    let word = u64::from_le_bytes(bytes[2..10].try_into().unwrap());
    assert_eq!((word >> 10) & 1023, 500);
    assert_eq!((word >> 30) & 1023, 250);
    let mut raw = [0; 34];
    raw[..32].copy_from_slice(&bytes[1..]);
    assert_eq!(feedback(&raw), Feedback::LedOnly);
    raw[32] = 1;
    raw[0] = 0x7f;
    raw.copy_within(1..6, 11);
    let Feedback::Rumble(f) = feedback(&raw) else {
        panic!()
    };
    assert_eq!(f.left.extra, 2);
    assert_eq!(f.left.samples[2], frame.left.samples[0]);
    assert_eq!(f.encode(47, 1.0)[1..], raw[..32]);
    for ms in 0..=1000 {
        let (f, _) = step(5, ms * 10000);
        assert_eq!(
            f != Frame::default(),
            matches!(ms,0..=69|300..=369|600..=669)
        );
    }
}

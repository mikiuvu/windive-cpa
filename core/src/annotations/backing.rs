use serde_json::{Map, Value, json};

use super::board::Palette;

const LUMINANCE: [f64; 3] = [0.2126, 0.7152, 0.0722];
const DARK_INK_ABOVE: f64 = 0.179;
const PANEL_ALPHA: f64 = 0.92;

fn linear(channel: f64) -> f64 {
    if channel <= 0.04045 { channel / 12.92 } else { ((channel + 0.055) / 1.055).powf(2.4) }
}

fn luminance(color: [f64; 4]) -> f64 {
    LUMINANCE.iter().zip(color).map(|(weight, channel)| weight * linear(channel)).sum()
}

fn low_contrast_neutral(color: [f64; 4], fill: [f64; 4]) -> bool {
    let [r, g, b, _] = color;
    if r.max(g).max(b) - r.min(g).min(b) >= 0.15 {
        return false;
    }
    let (a, b) = (luminance(color), luminance(fill));
    (a.max(b) + 0.05) / (a.min(b) + 0.05) < 2.5
}

pub fn ink_on(background: [f64; 4]) -> [f64; 4] {
    let ink = if luminance(background) > DARK_INK_ABOVE { 0.0 } else { 1.0 };
    [ink, ink, ink, 1.0]
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Backing {
    Off,
    Automatic,
    Given([f64; 4]),
}

impl Backing {
    pub fn dress(self, label: &mut Map<String, Value>, named: bool, palette: &Palette) {
        let [r, g, b, _] = palette.window;
        let [red, green, blue, _] = palette.text;
        let (ink, fill) = match self {
            Backing::Off => (palette.text, None),
            Backing::Automatic => ([red, green, blue, 1.0], Some([r, g, b, PANEL_ALPHA])),
            Backing::Given(fill) => (ink_on(fill), Some(fill)),
        };
        if !named {
            label.insert("color".into(), json!(ink));
        } else if let (Backing::Automatic, Some(fill), Some(color)) = (self, fill, label.get("color"))
            && let Ok(requested) = <[f64; 4] as serde::Deserialize>::deserialize(color)
            && low_contrast_neutral(requested, fill)
        {
            label.insert("color".into(), json!(ink_on(fill)));
        }
        label.insert("background".into(), json!(fill));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::annotations::{api, board::Board};

    fn text(board: &mut Board, color: Option<&str>, window: f64) -> Value {
        let mut fields = json!({"tool": "text1", "points": ["500,620"], "text": "你好"});
        if let Some(color) = color {
            fields["color"] = json!(color);
        }
        let request = json!({
            "op": "perform", "command": {"type": "computer.ink", "fields": fields},
            "frame": {"width": 1280, "height": 720, "bounds": [0, 0, 1280, 720]},
            "window": [window, window, window, 1.0]
        });
        api::call(Some(board), &request)["ok"]["effects"][0]["add"]["label"]["color"].take()
    }

    #[test]
    fn white_on_light_becomes_black() {
        assert_eq!(text(&mut Board::default(), Some("white"), 1.0), json!([0.0, 0.0, 0.0, 1.0]));
    }

    #[test]
    fn black_on_dark_becomes_white() {
        assert_eq!(text(&mut Board::default(), Some("black"), 32.0 / 255.0), json!([1.0, 1.0, 1.0, 1.0]));
    }

    #[test]
    fn yellow_on_light_stays_yellow() {
        assert_eq!(text(&mut Board::default(), Some("yellow"), 1.0), json!([1.0, 0.8, 0.0, 1.0]));
    }

    #[test]
    fn inherited_white_adapts_to_each_platter_without_changing_the_pen() {
        let mut board = Board::default();
        text(&mut board, Some("white"), 1.0);
        assert_eq!(text(&mut board, None, 1.0), json!([0.0, 0.0, 0.0, 1.0]));
        assert_eq!(text(&mut board, None, 0.0), json!([1.0, 1.0, 1.0, 1.0]));
    }

    #[test]
    fn grey_turns_from_white_to_black_ink_at_118() {
        let ink = |level: u8| {
            let grey = f64::from(level) / 255.0;
            ink_on([grey, grey, grey, 1.0])
        };
        assert!((0..=117).all(|level| ink(level) == [1.0; 4]));
        assert!((118..=255).all(|level| ink(level) == [0.0, 0.0, 0.0, 1.0]));
    }
}

//! The `var ACCENT = ...;` line at the top of overrides/menu.js, as edited from the Customize page.

fn accent_line(text: &str) -> Option<&str> {
    for line in text.lines() {
        let t = line.trim_start();
        if let Some(rest) = t.strip_prefix("var ACCENT") {
            if rest.trim_start().starts_with('=') {
                return Some(line);
            }
        }
    }
    None
}

/// Current value: `Ok(None)` means `null` (keep Lunar's blue), `Ok(Some(rgb))` a custom colour.
pub fn parse_accent(text: &str) -> Result<Option<[u8; 3]>, String> {
    let line = accent_line(text).ok_or("var ACCENT line not found in menu.js")?;
    let expr = match line.split_once('=') {
        Some((_, v)) => v,
        None => "",
    };
    let expr = expr.split("//").next().unwrap_or("").trim();
    let expr = expr.trim_end_matches(';').trim();
    if expr == "null" {
        return Ok(None);
    }
    let value = expr.strip_prefix('"').and_then(|v| v.strip_suffix('"')).unwrap_or(expr);
    parse_hex(value).map(Some).ok_or_else(|| format!("ACCENT is not #rrggbb or null: {expr}"))
}

pub fn parse_hex(s: &str) -> Option<[u8; 3]> {
    let h = s.strip_prefix('#')?;
    if !h.is_ascii() {
        return None;
    }
    let h = if h.len() == 3 {
        format!("{0}{0}{1}{1}{2}{2}", &h[0..1], &h[1..2], &h[2..3])
    } else {
        h.to_string()
    };
    if h.len() != 6 {
        return None;
    }
    Some([
        u8::from_str_radix(&h[0..2], 16).ok()?,
        u8::from_str_radix(&h[2..4], 16).ok()?,
        u8::from_str_radix(&h[4..6], 16).ok()?,
    ])
}

/// Replaces only the ACCENT line, keeping indentation, line endings and every other line.
pub fn set_accent(text: &str, rgb: Option<[u8; 3]>) -> Result<String, String> {
    let mut start = 0usize;
    for line in text.split_inclusive('\n') {
        let bare = line.trim_end_matches(['\r', '\n']);
        let t = bare.trim_start();
        if let Some(rest) = t.strip_prefix("var ACCENT") {
            if rest.trim_start().starts_with('=') {
                let indent = &bare[..bare.len() - t.len()];
                let ending = if line.ends_with("\r\n") {
                    "\r\n"
                } else if line.ends_with('\n') {
                    "\n"
                } else {
                    ""
                };
                let value = match rgb {
                    Some([r, g, b]) => format!("\"#{r:02x}{g:02x}{b:02x}\""),
                    None => "null".to_string(),
                };
                let mut out = String::with_capacity(text.len() + 16);
                out.push_str(&text[..start]);
                out.push_str(indent);
                out.push_str("var ACCENT = ");
                out.push_str(&value);
                out.push(';');
                out.push_str(ending);
                out.push_str(&text[start + line.len()..]);
                return Ok(out);
            }
        }
        start += line.len();
    }
    Err("var ACCENT line not found in menu.js".into())
}

#[cfg(test)]
mod tests {
    use super::*;

    const SAMPLE: &str = "  // comment\n  var ACCENT = \"#ffa22b\";\n  var BACKGROUND = null;\n";

    #[test]
    fn parses_hex_and_null() {
        assert_eq!(parse_accent(SAMPLE).unwrap(), Some([0xff, 0xa2, 0x2b]));
        assert_eq!(parse_accent("  var ACCENT = null;\n").unwrap(), None);
        assert_eq!(parse_accent("  var ACCENT = \"#f80\"; // orange\n").unwrap(), Some([0xff, 0x88, 0x00]));
    }

    #[test]
    fn set_accent_only_touches_that_line() {
        let out = set_accent(SAMPLE, Some([0x12, 0x34, 0x56])).unwrap();
        assert!(out.contains("  var ACCENT = \"#123456\";\n"));
        assert!(out.contains("  var BACKGROUND = null;\n"));
        assert!(out.starts_with("  // comment\n"));
        let out = set_accent(&out, None).unwrap();
        assert!(out.contains("  var ACCENT = null;\n"));
        assert_eq!(parse_accent(&out).unwrap(), None);
    }

    #[test]
    fn preserves_crlf_and_reports_a_missing_line() {
        let text = "var ACCENT = \"#ffa22b\";\r\nvar BACKGROUND = null;\r\n";
        let out = set_accent(text, Some([1, 2, 3])).unwrap();
        assert_eq!(out, "var ACCENT = \"#010203\";\r\nvar BACKGROUND = null;\r\n");
        assert!(set_accent("no accent here\n", Some([1, 2, 3])).is_err());
    }
}

//! Classic-Lunar look: near-black background, slate cards, one accent colour (blue unless the
//! launcherAccent setting says otherwise), big bold launch button.
use egui::{
    Align2, Color32, CornerRadius, FontData, FontDefinitions, FontFamily, FontId, Margin, Rect, Response, RichText, Sense,
    Stroke, StrokeKind, Ui, Vec2,
};
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::Arc;

pub const BG: Color32 = Color32::from_rgb(13, 15, 19);
pub const TOPBAR: Color32 = Color32::from_rgb(18, 20, 26);
pub const CARD: Color32 = Color32::from_rgb(24, 27, 34);
pub const CARD_HI: Color32 = Color32::from_rgb(31, 35, 44);
pub const BORDER: Color32 = Color32::from_rgb(40, 45, 56);
pub const TEXT: Color32 = Color32::from_rgb(232, 234, 240);
pub const MUTED: Color32 = Color32::from_rgb(138, 145, 160);
pub const DEFAULT_ACCENT: Color32 = Color32::from_rgb(47, 128, 237);
static ACCENT_RGB: AtomicU32 = AtomicU32::new(0x2f80ed);

/// The accent colour (launcherAccent in launcher-settings.json, else blue).
pub fn accent() -> Color32 {
    let v = ACCENT_RGB.load(Ordering::Relaxed);
    Color32::from_rgb((v >> 16) as u8, (v >> 8) as u8, v as u8)
}

/// The accent, lighter: hover states and highlights.
pub fn accent_hi() -> Color32 {
    lerp_color(accent(), Color32::WHITE, 0.16)
}

/// Changes the accent everywhere, at once.
pub fn set_accent(ctx: &egui::Context, c: Color32) {
    ACCENT_RGB.store(((c.r() as u32) << 16) | ((c.g() as u32) << 8) | c.b() as u32, Ordering::Relaxed);
    let mut style = (*ctx.style()).clone();
    paint_accent(&mut style.visuals);
    ctx.set_style(style);
    ctx.request_repaint();
}

fn paint_accent(v: &mut egui::Visuals) {
    v.selection.bg_fill = accent().linear_multiply(0.6);
    v.selection.stroke = Stroke::new(1.0_f32, accent_hi());
    v.hyperlink_color = accent_hi();
    v.widgets.hovered.bg_stroke = Stroke::new(1.0_f32, accent());
    v.widgets.active.bg_fill = accent();
    v.widgets.active.weak_bg_fill = accent();
}
pub const SOLAR: Color32 = Color32::from_rgb(255, 176, 46);
pub const OK: Color32 = Color32::from_rgb(52, 199, 120);
pub const WARN: Color32 = Color32::from_rgb(245, 166, 35);
pub const BAD: Color32 = Color32::from_rgb(235, 87, 87);

pub fn bold(size: f32) -> FontId {
    FontId::new(size, FontFamily::Name("bold".into()))
}

/// Uses Segoe UI from Windows when available (nothing is bundled), otherwise egui's default font.
pub fn setup(ctx: &egui::Context) {
    let mut fonts = FontDefinitions::default();
    let windir = std::env::var("WINDIR").unwrap_or_else(|_| "C:\\Windows".into());
    let mut bold_family = Vec::new();
    if let Ok(b) = std::fs::read(format!("{windir}\\Fonts\\segoeui.ttf")) {
        fonts.font_data.insert("segoe".into(), Arc::new(FontData::from_owned(b)));
        fonts.families.entry(FontFamily::Proportional).or_default().insert(0, "segoe".into());
    }
    if let Ok(b) = std::fs::read(format!("{windir}\\Fonts\\segoeuib.ttf")) {
        fonts.font_data.insert("segoe_bold".into(), Arc::new(FontData::from_owned(b)));
        bold_family.push("segoe_bold".to_string());
    }
    bold_family.extend(fonts.families.get(&FontFamily::Proportional).cloned().unwrap_or_default());
    fonts.families.insert(FontFamily::Name("bold".into()), bold_family);
    ctx.set_fonts(fonts);

    let mut style = (*ctx.style()).clone();
    style.spacing.item_spacing = Vec2::new(8.0, 7.0);
    style.spacing.button_padding = Vec2::new(12.0, 6.0);
    style.spacing.interact_size.y = 28.0;
    style.text_styles.insert(egui::TextStyle::Body, FontId::proportional(14.0));
    style.text_styles.insert(egui::TextStyle::Button, FontId::proportional(14.0));
    style.text_styles.insert(egui::TextStyle::Small, FontId::proportional(12.0));
    style.text_styles.insert(egui::TextStyle::Monospace, FontId::monospace(12.5));
    let v = &mut style.visuals;
    *v = egui::Visuals::dark();
    v.panel_fill = BG;
    v.window_fill = CARD;
    v.extreme_bg_color = Color32::from_rgb(14, 16, 21);
    v.faint_bg_color = CARD_HI;
    v.widgets.noninteractive.fg_stroke = Stroke::new(1.0_f32, TEXT);
    v.widgets.inactive.fg_stroke = Stroke::new(1.0_f32, TEXT);
    v.widgets.hovered.fg_stroke = Stroke::new(1.0_f32, Color32::WHITE);
    v.window_stroke = Stroke::new(1.0_f32, BORDER);
    v.window_corner_radius = CornerRadius::same(10);
    for w in [&mut v.widgets.inactive, &mut v.widgets.hovered, &mut v.widgets.active, &mut v.widgets.open] {
        w.corner_radius = CornerRadius::same(6);
    }
    v.widgets.noninteractive.bg_stroke = Stroke::new(1.0_f32, BORDER);
    v.widgets.inactive.bg_fill = CARD_HI;
    v.widgets.inactive.weak_bg_fill = CARD_HI;
    v.widgets.inactive.bg_stroke = Stroke::new(1.0_f32, BORDER);
    v.widgets.hovered.bg_fill = Color32::from_rgb(40, 46, 58);
    v.widgets.hovered.weak_bg_fill = Color32::from_rgb(40, 46, 58);
    paint_accent(v);
    ctx.set_style(style);
}

pub fn card_frame() -> egui::Frame {
    egui::Frame::new()
        .fill(CARD)
        .stroke(Stroke::new(1.0_f32, BORDER))
        .corner_radius(CornerRadius::same(10))
        .inner_margin(Margin::same(16))
}

/// A titled card that fills the available width.
pub fn card<R>(ui: &mut Ui, title: &str, add: impl FnOnce(&mut Ui) -> R) -> R {
    card_frame()
        .show(ui, |ui| {
            ui.set_width(ui.available_width());
            if !title.is_empty() {
                ui.label(RichText::new(title.to_uppercase()).font(bold(13.0)).color(MUTED));
                ui.add_space(4.0);
            }
            add(ui)
        })
        .inner
}

/// iOS-style switch (egui demo pattern).
pub fn toggle(ui: &mut Ui, on: &mut bool) -> Response {
    let size = Vec2::new(40.0, 22.0);
    let (rect, mut resp) = ui.allocate_exact_size(size, Sense::click());
    if resp.clicked() {
        *on = !*on;
        resp.mark_changed();
    }
    if ui.is_rect_visible(rect) {
        let t = ui.ctx().animate_bool_responsive(resp.id, *on);
        let off = Color32::from_rgb(58, 63, 75);
        let fill = lerp_color(off, accent(), t);
        let r = rect.height() / 2.0;
        ui.painter().rect(rect, CornerRadius::same(11), fill, Stroke::NONE, StrokeKind::Inside);
        let x = egui::lerp((rect.left() + r)..=(rect.right() - r), t);
        ui.painter().circle_filled(egui::pos2(x, rect.center().y), r - 3.0, Color32::WHITE);
    }
    resp
}

pub fn lerp_color(a: Color32, b: Color32, t: f32) -> Color32 {
    let l = |x: u8, y: u8| (x as f32 + (y as f32 - x as f32) * t).round() as u8;
    Color32::from_rgb(l(a.r(), b.r()), l(a.g(), b.g()), l(a.b(), b.b()))
}

/// Top navigation tab with an accent underline when selected.
pub fn nav_tab(ui: &mut Ui, label: &str, selected: bool) -> Response {
    let font = bold(13.5);
    let galley = ui.painter().layout_no_wrap(label.to_string(), font.clone(), TEXT);
    let size = Vec2::new(galley.size().x + 28.0, 56.0);
    let (rect, resp) = ui.allocate_exact_size(size, Sense::click());
    let color = if selected { TEXT } else if resp.hovered() { Color32::from_rgb(200, 205, 215) } else { MUTED };
    ui.painter().text(rect.center(), Align2::CENTER_CENTER, label, font, color);
    if selected {
        let bar = Rect::from_min_max(egui::pos2(rect.left() + 12.0, rect.bottom() - 3.0), egui::pos2(rect.right() - 12.0, rect.bottom()));
        ui.painter().rect_filled(bar, CornerRadius::same(2), accent());
    }
    resp.on_hover_cursor(egui::CursorIcon::PointingHand)
}

/// Small pill with a remove cross; returns true when the cross was clicked.
pub fn chip(ui: &mut Ui, text: &str) -> bool {
    let mut removed = false;
    egui::Frame::new()
        .fill(Color32::from_rgb(36, 52, 80))
        .stroke(Stroke::new(1.0_f32, Color32::from_rgb(52, 82, 130)))
        .corner_radius(CornerRadius::same(12))
        .inner_margin(Margin { left: 10, right: 4, top: 2, bottom: 2 })
        .show(ui, |ui| {
            ui.spacing_mut().item_spacing.x = 4.0;
            ui.horizontal(|ui| {
                ui.label(RichText::new(text).size(13.0));
                let x = ui.add(egui::Button::new(RichText::new("✕").size(11.0).color(MUTED)).frame(false));
                if x.on_hover_text("Remove").clicked() {
                    removed = true;
                }
            });
        });
    removed
}

pub fn pretty(key: &str) -> String {
    if key == "isEnabled" {
        return "Enabled".into();
    }
    let mut s = String::new();
    let chars: Vec<char> = key.chars().collect();
    for (i, c) in chars.iter().enumerate() {
        if i == 0 {
            s.extend(c.to_uppercase());
        } else if c.is_uppercase() && !chars[i - 1].is_uppercase() {
            s.push(' ');
            s.push(*c);
        } else {
            s.push(*c);
        }
    }
    s
}

pub fn status_dot(ui: &mut Ui, color: Color32) {
    let (rect, _) = ui.allocate_exact_size(Vec2::splat(10.0), Sense::hover());
    ui.painter().circle_filled(rect.center(), 4.5, color);
}

pub fn primary_button(text: &str) -> egui::Button<'static> {
    egui::Button::new(RichText::new(text.to_string()).font(bold(13.5)).color(Color32::WHITE))
        .fill(accent())
        .corner_radius(CornerRadius::same(6))
}

pub fn ghost_button(text: &str) -> egui::Button<'static> {
    egui::Button::new(RichText::new(text.to_string()).size(13.5))
        .fill(CARD_HI)
        .stroke(Stroke::new(1.0_f32, BORDER))
        .corner_radius(CornerRadius::same(6))
}

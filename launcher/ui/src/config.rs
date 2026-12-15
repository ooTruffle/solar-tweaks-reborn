//! Solar Engine config.json editing. The layout is generic: whatever modules/keys are in the file
//! (plus any the schema from Configuration.kt says are missing) are shown; unknown keys are kept.
use crate::theme::{self, chip, pretty, toggle, BORDER, CARD_HI, MUTED};
use egui::{RichText, Ui};
use serde_json::{Map, Value};
use std::collections::HashMap;
use std::path::PathBuf;

pub struct ConfigDoc {
    pub path: PathBuf,
    pub root: Value,
    pub loaded_disk: String,
    pub baseline: String,
    indent: String,
    trailing: String,
    pub error: Option<String>,
    pub added: usize,
    inputs: HashMap<String, String>,
    raw: HashMap<String, String>,
    pub readme: HashMap<String, String>,
}

impl ConfigDoc {
    pub fn load(path: PathBuf, schema: Option<&Value>) -> Self {
        let mut d = ConfigDoc {
            path,
            root: Value::Object(Map::new()),
            loaded_disk: String::new(),
            baseline: String::new(),
            indent: "  ".into(),
            trailing: "\n".into(),
            error: None,
            added: 0,
            inputs: HashMap::new(),
            raw: HashMap::new(),
            readme: HashMap::new(),
        };
        d.readme = read_readme(&d.path);
        let text = std::fs::read_to_string(&d.path).unwrap_or_default();
        d.loaded_disk = text.clone();
        let t = text.trim_start_matches('\u{feff}');
        d.indent = detect_indent(t);
        d.trailing = if t.ends_with("\r\n") { "\r\n".into() } else if t.ends_with('\n') { "\n".into() } else { String::new() };
        match serde_json::from_str::<Value>(if t.trim().is_empty() { "{}" } else { t }) {
            Ok(v) if v.is_object() => d.root = v,
            Ok(_) => d.error = Some("config.json is not a JSON object".into()),
            Err(e) => d.error = Some(format!("config.json could not be parsed: {e}")),
        }
        if d.error.is_none() {
            if let Some(s) = schema {
                d.added = add_missing(&mut d.root, s);
            }
        }
        d.baseline = d.serialize();
        d
    }

    pub fn serialize(&self) -> String {
        let mut out = Vec::new();
        let fmt = serde_json::ser::PrettyFormatter::with_indent(self.indent.as_bytes());
        let mut ser = serde_json::Serializer::with_formatter(&mut out, fmt);
        serde::Serialize::serialize(&self.root, &mut ser).ok();
        String::from_utf8(out).unwrap_or_default() + &self.trailing
    }

    pub fn dirty(&self) -> bool {
        self.error.is_none() && (self.serialize() != self.baseline || self.added > 0)
    }

    pub fn changed_on_disk(&self) -> bool {
        std::fs::read_to_string(&self.path).unwrap_or_default() != self.loaded_disk
    }

    /// Writes through a temp file + rename, keeps config.json.bak.
    pub fn write(&mut self) -> Result<(), String> {
        let text = self.serialize();
        if self.path.exists() {
            let _ = std::fs::copy(&self.path, self.path.with_extension("json.bak"));
        }
        let tmp = self.path.with_extension("json.tmp");
        std::fs::write(&tmp, &text).map_err(|e| e.to_string())?;
        std::fs::rename(&tmp, &self.path).map_err(|e| e.to_string())?;
        self.loaded_disk = text.clone();
        self.baseline = text;
        self.added = 0;
        Ok(())
    }

    /// Forces the next save to write even if the result happens to equal the loaded baseline.
    pub fn mark_for_save(&mut self) {
        self.baseline.clear();
    }

    /// Replaces the whole config with the defaults from Configuration.kt.
    pub fn reset_to_defaults(&mut self, schema: Option<&Value>) -> Result<(), String> {
        let def = schema
            .and_then(|s| s.get("default"))
            .filter(|d| d.is_object())
            .ok_or("The engine schema has no defaults.")?;
        self.root = def.clone();
        self.error = None;
        self.added = 0;
        self.inputs.clear();
        self.raw.clear();
        Ok(())
    }

    /// "recommended" = the engine defaults; "minimal" = privacy only; "all" = every module and option on.
    pub fn apply_preset(&mut self, schema: Option<&Value>, which: &str) -> Result<(), String> {
        self.reset_to_defaults(schema)?;
        let Some(modules) = self.root.get_mut("modules").and_then(|m| m.as_object_mut()) else {
            return Err("The engine defaults have no modules object.".into());
        };
        match which {
            "minimal" => {
                for (name, module) in modules.iter_mut() {
                    if let Value::Object(o) = module {
                        o.insert("isEnabled".into(), Value::Bool(name == "privacy"));
                    }
                }
            }
            "all" => {
                for (_, module) in modules.iter_mut() {
                    if let Value::Object(o) = module {
                        o.insert("isEnabled".into(), Value::Bool(true));
                    }
                    all_true(module);
                }
            }
            _ => {}
        }
        Ok(())
    }

    /// Parse a config.json and replace the editor's contents with it.
    pub fn import(&mut self, text: &str, schema: Option<&Value>) -> Result<(), String> {
        let mut v: Value = serde_json::from_str(text.trim_start_matches('\u{feff}')).map_err(|e| format!("not valid JSON: {e}"))?;
        if !v.is_object() {
            return Err("the file is not a JSON object".into());
        }
        if !v.get("modules").map(|m| m.is_object()).unwrap_or(false) {
            return Err("the file has no \"modules\" object".into());
        }
        let added = match schema {
            Some(s) => add_missing(&mut v, s),
            None => 0,
        };
        self.root = v;
        self.error = None;
        self.added = added;
        self.inputs.clear();
        self.raw.clear();
        Ok(())
    }

    /// Draws every module as a card. Returns nothing; edits go straight into `root`.
    pub fn ui(&mut self, ui: &mut Ui, schema: Option<&Value>) {
        if let Some(e) = &self.error {
            ui.colored_label(theme::BAD, e);
            return;
        }
        let mod_schema = schema.and_then(|s| child(s, "modules"));
        let inputs = &mut self.inputs;
        let raw = &mut self.raw;
        let readme = &self.readme;
        let Value::Object(root) = &mut self.root else { return };
        if let Some(Value::Object(modules)) = root.get_mut("modules") {
            let keys: Vec<String> = modules.keys().cloned().collect();
            let width = ui.available_width();
            let cols = if width > 900.0 { 2 } else { 1 };
            let col_w = (width - 12.0 * (cols as f32 - 1.0)) / cols as f32;
            for row in keys.chunks(cols) {
                ui.horizontal_top(|ui| {
                    for key in row {
                        let ns = mod_schema.and_then(|s| child(s, key));
                        if let Some(v) = modules.get_mut(key) {
                            ui.allocate_ui_with_layout(egui::vec2(col_w, 0.0), egui::Layout::top_down(egui::Align::Min), |ui| {
                                ui.set_width(col_w);
                                module_card(ui, key, v, ns, inputs, raw, readme);
                            });
                        }
                    }
                });
                ui.add_space(4.0);
            }
        }
        let others: Vec<String> = root.keys().filter(|k| *k != "modules").cloned().collect();
        if !others.is_empty() {
            theme::card(ui, "General", |ui| {
                for k in others {
                    let ns = schema.and_then(|s| child(s, &k));
                    if let Some(v) = root.get_mut(&k) {
                        field(ui, &k, &k, v, ns, inputs, raw, readme);
                    }
                }
            });
        }
    }
}

fn all_true(v: &mut Value) {
    match v {
        Value::Bool(b) => *b = true,
        Value::Object(o) => {
            for (_, x) in o.iter_mut() {
                all_true(x);
            }
        }
        Value::Array(a) => {
            for x in a {
                all_true(x);
            }
        }
        _ => {}
    }
}

fn read_readme(config: &PathBuf) -> HashMap<String, String> {
    // Fallback descriptions from the "Tweaks" table in README.md next to config.json.
    let mut m = HashMap::new();
    let Some(dir) = config.parent() else { return m };
    let Ok(text) = std::fs::read_to_string(dir.join("README.md")) else { return m };
    for line in text.lines() {
        let cols: Vec<&str> = line.split('|').map(|c| c.trim()).collect();
        if cols.len() >= 5 && cols[1].starts_with('`') && cols[1].ends_with('`') {
            let key = cols[1].trim_matches('`').to_string();
            let desc = cols[3].replace("**", "").replace('`', "");
            if !key.contains(' ') && !key.contains('.') || key.matches('.').count() == 1 {
                m.insert(key, desc);
            }
        }
    }
    m
}

fn detect_indent(text: &str) -> String {
    for line in text.lines() {
        let n = line.len() - line.trim_start_matches([' ', '\t']).len();
        if n > 0 && n < line.len() {
            return line[..n].to_string();
        }
    }
    "  ".into()
}

pub fn child<'a>(node: &'a Value, name: &str) -> Option<&'a Value> {
    node.get("children")?.as_array()?.iter().find(|c| c.get("name").and_then(|n| n.as_str()) == Some(name))
}

fn desc_of<'a>(ns: Option<&'a Value>) -> &'a str {
    ns.and_then(|n| n.get("description")).and_then(|d| d.as_str()).unwrap_or("")
}

/// Adds keys the schema knows but the file lacks; never changes or removes existing keys.
pub fn add_missing(target: &mut Value, node: &Value) -> usize {
    let mut n = 0;
    let (Some(obj), Some(children)) = (target.as_object_mut(), node.get("children").and_then(|c| c.as_array())) else { return 0 };
    for c in children {
        let Some(name) = c.get("name").and_then(|v| v.as_str()) else { continue };
        let kind = c.get("kind").and_then(|v| v.as_str()).unwrap_or("");
        if !obj.contains_key(name) {
            if kind != "Unknown" {
                obj.insert(name.to_string(), c.get("default").cloned().unwrap_or(Value::Null));
                n += 1;
            }
        } else if kind == "Object" {
            n += add_missing(obj.get_mut(name).unwrap(), c);
        }
    }
    n
}

fn module_card(
    ui: &mut Ui,
    key: &str,
    v: &mut Value,
    ns: Option<&Value>,
    inputs: &mut HashMap<String, String>,
    raw: &mut HashMap<String, String>,
    readme: &HashMap<String, String>,
) {
    theme::card_frame().show(ui, |ui| {
        ui.set_width(ui.available_width());
        let Value::Object(obj) = v else {
            field(ui, key, key, v, ns, inputs, raw, readme);
            return;
        };
        ui.horizontal(|ui| {
            ui.label(RichText::new(pretty(key)).font(theme::bold(16.0)));
            ui.label(RichText::new(key).size(11.5).color(MUTED));
            if let Some(Value::Bool(b)) = obj.get_mut("isEnabled") {
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    toggle(ui, b).on_hover_text("isEnabled");
                });
            }
        });
        let mut d = desc_of(ns).to_string();
        if d.is_empty() {
            d = readme.get(key).cloned().unwrap_or_default();
        }
        if ns.is_none() {
            d = format!("{d} (not in this engine build's schema; kept as-is)").trim().to_string();
        }
        if !d.is_empty() {
            ui.label(RichText::new(d).size(12.5).color(MUTED));
        }
        let enabled = obj.get("isEnabled").and_then(|b| b.as_bool()).unwrap_or(true);
        let keys: Vec<String> = obj.keys().filter(|k| *k != "isEnabled").cloned().collect();
        if !keys.is_empty() {
            ui.add_space(4.0);
            ui.separator();
        }
        ui.add_enabled_ui(enabled, |ui| {
            for k in keys {
                let cns = ns.and_then(|s| child(s, &k));
                let path = format!("{key}.{k}");
                if let Some(cv) = obj.get_mut(&k) {
                    field(ui, &k, &path, cv, cns, inputs, raw, readme);
                }
            }
        });
    });
}

#[allow(clippy::too_many_arguments)]
fn field(
    ui: &mut Ui,
    key: &str,
    path: &str,
    v: &mut Value,
    ns: Option<&Value>,
    inputs: &mut HashMap<String, String>,
    raw: &mut HashMap<String, String>,
    readme: &HashMap<String, String>,
) {
    let mut desc = desc_of(ns).to_string();
    if desc.is_empty() {
        desc = readme.get(path).cloned().unwrap_or_default();
    }
    let small = |ui: &mut Ui, d: &str| {
        if !d.is_empty() {
            ui.label(RichText::new(d).size(12.0).color(MUTED));
        }
    };
    match v {
        Value::Bool(b) => {
            ui.horizontal(|ui| {
                ui.label(pretty(key));
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    toggle(ui, b).on_hover_text(key);
                });
            });
            small(ui, &desc);
        }
        Value::String(s) => {
            ui.label(pretty(key));
            small(ui, &desc);
            ui.add(egui::TextEdit::singleline(s).desired_width(f32::INFINITY));
        }
        Value::Number(_) => {
            ui.label(pretty(key));
            small(ui, &desc);
            let buf = raw.entry(path.to_string()).or_insert_with(|| v.to_string());
            let r = ui.add(egui::TextEdit::singleline(buf).desired_width(160.0));
            match serde_json::from_str::<Value>(buf.trim()) {
                Ok(n @ Value::Number(_)) => {
                    if r.changed() {
                        *v = n;
                    }
                }
                _ => {
                    ui.colored_label(theme::BAD, "must be a number");
                }
            }
        }
        Value::Array(items) if items.iter().all(|x| x.is_string()) => {
            ui.label(pretty(key));
            small(ui, &desc);
            string_list(ui, path, items, ns, inputs);
        }
        Value::Object(obj) => {
            egui::Frame::new().fill(CARD_HI).stroke(egui::Stroke::new(1.0_f32, BORDER)).corner_radius(8).inner_margin(10).show(ui, |ui| {
                ui.set_width(ui.available_width());
                ui.label(RichText::new(pretty(key)).font(theme::bold(14.0)));
                small(ui, &desc);
                let keys: Vec<String> = obj.keys().cloned().collect();
                for k in keys {
                    let cns = ns.and_then(|s| child(s, &k));
                    if let Some(cv) = obj.get_mut(&k) {
                        field(ui, &k, &format!("{path}.{k}"), cv, cns, inputs, raw, readme);
                    }
                }
            });
        }
        other => {
            ui.label(format!("{}  (raw JSON)", pretty(key)));
            small(ui, &desc);
            let buf = raw.entry(path.to_string()).or_insert_with(|| other.to_string());
            if ui.add(egui::TextEdit::singleline(buf).desired_width(f32::INFINITY).code_editor()).changed() {
                if let Ok(nv) = serde_json::from_str::<Value>(buf) {
                    *other = nv;
                }
            }
        }
    }
    ui.add_space(4.0);
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn schema() -> Value {
        json!({
            "name": "Configuration", "kind": "Object",
            "default": {
                "modules": {
                    "windowTitle": {"isEnabled": true, "showEngineVersion": true},
                    "privacy": {"isEnabled": true, "blockAnalytics": true}
                }
            },
            "children": [{
                "name": "modules", "kind": "Object", "default": {},
                "children": [
                    {"name": "windowTitle", "kind": "Object", "default": {"isEnabled": true, "showEngineVersion": true}, "children": []},
                    {"name": "privacy", "kind": "Object", "default": {"isEnabled": true, "blockAnalytics": true}, "children": []}
                ]
            }]
        })
    }

    fn doc(root: Value) -> ConfigDoc {
        ConfigDoc {
            path: PathBuf::from("test-config.json"),
            root,
            loaded_disk: String::new(),
            baseline: String::new(),
            indent: "  ".into(),
            trailing: "\n".into(),
            error: None,
            added: 0,
            inputs: HashMap::new(),
            raw: HashMap::new(),
            readme: HashMap::new(),
        }
    }

    #[test]
    fn schema_additions_count_as_dirty() {
        let s = schema();
        let mut d = doc(json!({"modules": {}}));
        d.added = add_missing(&mut d.root, &s);
        d.baseline = d.serialize();
        assert!(d.added > 0);
        assert!(d.dirty(), "new keys must enable Save even if the JSON equals the old baseline");
        d.added = 0;
        assert!(!d.dirty());
    }

    #[test]
    fn minimal_preset_keeps_only_privacy_enabled() {
        let s = schema();
        let mut d = doc(json!({"modules": {}}));
        d.apply_preset(Some(&s), "minimal").unwrap();
        assert_eq!(d.root["modules"]["privacy"]["isEnabled"], json!(true));
        assert_eq!(d.root["modules"]["windowTitle"]["isEnabled"], json!(false));
    }

    #[test]
    fn import_validates_and_fills_missing_keys() {
        let s = schema();
        let mut d = doc(json!({"modules": {}}));
        d.import(r#"{"modules":{"privacy":{"isEnabled":false}}}"#, Some(&s)).unwrap();
        assert_eq!(d.root["modules"]["privacy"]["isEnabled"], json!(false));
        assert!(d.root["modules"]["windowTitle"].is_object());
        assert!(d.import(r#"{"modules":[]}"#, Some(&s)).is_err());
        assert!(d.import("not json", Some(&s)).is_err());
    }
}

fn string_list(ui: &mut Ui, path: &str, items: &mut Vec<Value>, ns: Option<&Value>, inputs: &mut HashMap<String, String>) {
    let mut remove = None;
    ui.horizontal_wrapped(|ui| {
        for (i, it) in items.iter().enumerate() {
            if chip(ui, it.as_str().unwrap_or("")) {
                remove = Some(i);
            }
        }
        if items.is_empty() {
            ui.label(RichText::new("(empty)").color(MUTED));
        }
    });
    if let Some(i) = remove {
        items.remove(i);
    }
    let existing: Vec<String> = items.iter().filter_map(|x| x.as_str().map(String::from)).collect();
    let suggestions: Vec<String> = ns
        .and_then(|n| n.get("suggestions"))
        .and_then(|s| s.as_array())
        .map(|a| a.iter().filter_map(|x| x.as_str().map(String::from)).filter(|x| !existing.contains(x)).collect())
        .unwrap_or_default();
    let buf = inputs.entry(path.to_string()).or_default();
    let mut add: Option<String> = None;
    ui.horizontal(|ui| {
        if !suggestions.is_empty() {
            egui::ComboBox::from_id_salt(format!("sug-{path}")).selected_text("Add known…").width(150.0).show_ui(ui, |ui| {
                for s in &suggestions {
                    if ui.selectable_label(false, s).clicked() {
                        add = Some(s.clone());
                    }
                }
            });
        }
        let r = ui.add(egui::TextEdit::singleline(buf).hint_text("or type a name").desired_width(160.0));
        let enter = r.lost_focus() && ui.input(|i| i.key_pressed(egui::Key::Enter));
        if (ui.add(theme::ghost_button("Add")).clicked() || enter) && !buf.trim().is_empty() {
            add = Some(buf.trim().to_string());
            buf.clear();
        }
    });
    if let Some(a) = add {
        if !existing.contains(&a) {
            items.push(Value::String(a));
        }
    }
}

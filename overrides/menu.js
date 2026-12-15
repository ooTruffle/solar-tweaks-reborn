/*
  Solar Engine: main-menu cleanup for parts Lunar draws without a Java-side switch.
  (Buttons and the Discord / Advent / Wrapped cards are removed in config.json -> mainMenu.)

  Lunar's menu uses generated class names, so these rules find things by their visible
  text or colour and hide the surrounding widget. Set any entry to false to keep that item.
*/
(function () {
  var HIDE = {
    giftGauntlet: true, // "Gift Gauntlet" box + leaderboard podium (bottom left)
    giftsPill: true,    // "0 gifts" pill (top right)
    coinsPill: true,    // gold coin balance pill (top right)
    promoBadges: true,  // small "NEW" / "SALE" / "% OFF" style tags
    lunarPlus: true     // "Get Lunar+" / "Upgrade to Lunar+" upsells
  };
  // Where the middle of the logo + Singleplayer/Multiplayer group sits, as a fraction of the
  // window height (0.5 = dead centre, smaller = higher). Lunar positions the group as if the
  // removed cards were still under it; this centres what is actually left.
  // Set to null to leave Lunar's own position.
  var STACK_CENTER = 0.42;

  // Main-menu logo. Lunar draws it as a 124x124 inline SVG with eight twinkling star layers on
  // top; this swaps the first for the image below (served from overrides/assets/...) and hides
  // the stars. Hats (Santa, anniversary, witch) are separate images and stay; hide the Santa hat
  // with "santaHat" in config.json -> mainMenu.hideCards. Set LOGO to null to keep Lunar's logo.
  var LOGO = "/assets/solar/logo.png";
  // Title shown under the main-menu logo, in the menu's own font. Set to "" for none.
  var TITLE = "Solar Tweaks";

  // Optional accent colour for Lunar's blue accents (the sky-blue palette in its index.css).
  // Set to null to keep Lunar's blue. #e74c3c is the Solar red used by the overlay assets.
  var ACCENT = "#e74c3c";
  // Optional main-menu background. Put the image at overrides/assets/solar/menu-bg.png and set
  // this to "/assets/solar/menu-bg.png". Set to null to keep Lunar's own background.
  var BACKGROUND = null;

  // Text that marks the page-level containers the Gauntlet rule must not climb into.
  // Shown in place of "Lunar Client" in every text of the UI (the menu footer, the pause and
  // settings screens). Set to "" to keep Lunar's name.
  var BRAND = "Solar Tweaks Reborn";

  var STOP_TEXT = /Lunar Client \d|Solar Tweaks Reborn \d|Not affiliated|Singleplayer/;

  function hide(el) {
    if (el && el.style && el.style.display !== "none") {
      el.style.setProperty("display", "none", "important");
      el.setAttribute("data-solar-hidden", "1");
    }
  }

  // Elements whose own text (not their children's) matches.
  function byText(re) {
    var out = [];
    var walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, null, false);
    var n;
    while ((n = walker.nextNode())) {
      if (re.test(n.nodeValue.trim()) && n.parentElement) out.push(n.parentElement);
    }
    return out;
  }

  // Climb while the parent is still only this widget (not a column holding other things).
  function widget(el, maxW, maxH) {
    var vw = window.innerWidth || 1, vh = window.innerHeight || 1;
    var cur = el;
    while (cur.parentElement && cur.parentElement !== document.body) {
      var p = cur.parentElement;
      var r = p.getBoundingClientRect();
      if (r.width > vw * maxW || r.height > vh * maxH) break;
      if (STOP_TEXT.test(p.textContent || "")) break;
      cur = p;
    }
    return cur;
  }

  // Climb through wrappers that only hold this one element.
  function pill(el) {
    var cur = el;
    while (cur.parentElement && cur.parentElement.children.length === 1 && cur.parentElement !== document.body) {
      cur = cur.parentElement;
    }
    var p = cur.parentElement;
    if (p && p.getBoundingClientRect().width < 260 && p.children.length <= 4) cur = p;
    return cur;
  }

  // The computed colour of a CSS variable, in the same format getComputedStyle reports.
  var colourCache = {};
  function cssColour(name) {
    if (colourCache[name]) return colourCache[name];
    var probe = document.createElement("div");
    probe.style.cssText = "position:absolute;width:0;height:0;background:var(" + name + ")";
    document.body.appendChild(probe);
    var c = getComputedStyle(probe).backgroundColor;
    probe.remove();
    // an unknown variable gives a transparent background: treat as "not found" and retry later
    if (!c || c === "transparent" || c === "rgba(0, 0, 0, 0)") return null;
    return (colourCache[name] = c);
  }

  function coinsPill() {
    var gold = cssColour("--colors-accents-shinny-gold-4");
    if (!gold) return;
    var els = document.body.getElementsByTagName("div");
    for (var i = 0; i < els.length; i++) {
      var el = els[i];
      if (el.getAttribute("data-solar-hidden")) continue;
      var r = el.getBoundingClientRect();
      if (r.top > 160 || r.height < 24 || r.height > 56 || r.width > 220) continue;
      if (getComputedStyle(el).backgroundColor === gold) hide(el);
    }
  }

  // The button around a text label (the label's nearest button-sized ancestor).
  function buttonOf(el) {
    var cur = el;
    for (var i = 0; i < 6 && cur; i++) {
      var r = cur.getBoundingClientRect();
      if (r.width >= 150 && r.height >= 24 && r.height <= 80) return cur;
      cur = cur.parentElement;
    }
    return el;
  }

  // The smallest container holding the logo and the buttons, plus the logo and the last button,
  // whose edges give the visible extent of the group.
  function stack() {
    var sp = byText(/^Singleplayer$/i)[0];
    var mp = byText(/^Multiplayer$/i)[0];
    if (!sp || !mp) return null;
    var vh = window.innerHeight || 1;
    var spTop = sp.getBoundingClientRect().top;
    var cur = sp;
    while (cur.parentElement && cur.parentElement !== document.body) {
      cur = cur.parentElement;
      // reached a page-level container (it also holds the footer): don't move the whole page
      if (/Not affiliated|Lunar Client \d|Solar Tweaks Reborn \d/.test(cur.textContent || "")) return null;
      if (!cur.contains(mp)) continue;
      var imgs = cur.querySelectorAll("img, svg");
      for (var k = 0; k < imgs.length; k++) {
        var ir = imgs[k].getBoundingClientRect();
        if (ir.width >= 60 && ir.bottom <= spTop + 1) return { box: cur, logo: imgs[k], last: buttonOf(mp) };
      }
    }
    return null;
  }

  function lift() {
    if (STACK_CENTER === null) return;
    var s = stack();
    if (!s) return;
    var applied = parseFloat(s.box.getAttribute("data-solar-lift") || "0");
    var top = s.logo.getBoundingClientRect().top - applied;
    var bottom = s.last.getBoundingClientRect().bottom - applied;
    var vh = window.innerHeight || 0;
    var shift = Math.round(vh * STACK_CENTER - (top + bottom) / 2);
    // never push the logo off the top
    shift = Math.max(shift, Math.round(vh * 0.04 - top));
    if (Math.abs(shift - applied) >= 1) {
      s.box.style.setProperty("transform", "translateY(" + shift + "px)", "important");
      s.box.setAttribute("data-solar-lift", String(shift));
    }
  }

  function isLogoLayer(img) {
    return img.getAttribute("width") === "124" && (img.getAttribute("src") || "").indexOf("data:image/svg+xml") === 0;
  }

  function swapLogo() {
    if (!LOGO) return;
    var imgs = document.body.getElementsByTagName("img");
    for (var i = 0; i < imgs.length; i++) {
      var base = imgs[i];
      if (base.getAttribute("data-solar-logo") || !isLogoLayer(base)) continue;
      var box = base.parentElement;
      if (!box) continue;
      var layers = [];
      for (var c = box.firstElementChild; c; c = c.nextElementSibling) {
        if (c !== base && c.tagName === "IMG" && isLogoLayer(c)) layers.push(c);
      }
      if (layers.length < 2) continue; // not the star-layered logo
      var original = base.getAttribute("src");
      base.setAttribute("data-solar-logo", "1");
      base.style.setProperty("object-fit", "contain");
      base.onerror = function () {
        // override missing: put Lunar's logo and stars back
        this.onerror = null;
        this.setAttribute("src", original);
        layers.forEach(function (l) { l.style.removeProperty("display"); });
      };
      base.setAttribute("src", LOGO);
      layers.forEach(function (l) { l.style.setProperty("display", "none", "important"); });
      return;
    }
  }

  // "Solar Tweaks" under the main-menu logo (the logo's box is one item of the button column).
  function addTitle() {
    if (!TITLE || document.querySelector("[data-solar-title]")) return;
    var imgs = document.body.getElementsByTagName("img");
    var box = null;
    for (var i = 0; i < imgs.length; i++) {
      if (imgs[i].getAttribute("data-solar-logo") || (isLogoLayer(imgs[i]) && imgs[i].parentElement &&
          imgs[i].parentElement.querySelectorAll("img").length >= 3)) { box = imgs[i].parentElement; break; }
    }
    if (!box || !box.parentElement) return;
    var t = document.createElement("div");
    t.setAttribute("data-solar-title", "1");
    t.textContent = TITLE;
    var st = t.style;
    st.setProperty("font-family", "var(--fonts-modern, 'DMSans', sans-serif)");
    st.setProperty("font-size", "30px");
    st.setProperty("font-weight", "700");
    st.setProperty("letter-spacing", "0.5px");
    st.setProperty("line-height", "1.1");
    st.setProperty("color", "#fff");
    st.setProperty("text-align", "center");
    st.setProperty("white-space", "nowrap");
    st.setProperty("text-shadow", "0 2px 6px rgba(0,0,0,0.45)");
    st.setProperty("margin", "2px 0 14px");
    st.setProperty("pointer-events", "none");
    st.setProperty("align-self", "center");
    box.parentElement.insertBefore(t, box.nextSibling);
  }

  function rebrand() {
    if (!BRAND) return;
    var walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, null, false);
    var n, hits = [];
    while ((n = walker.nextNode())) {
      if (n.nodeValue && n.nodeValue.indexOf("Lunar Client") >= 0) {
        var tag = n.parentElement && n.parentElement.tagName;
        if (tag !== "SCRIPT" && tag !== "STYLE" && tag !== "TEXTAREA") hits.push(n);
      }
    }
    // Changed after the walk; the new text no longer matches, so the observer settles.
    hits.forEach(function (t) { t.nodeValue = t.nodeValue.replace(/Lunar Client/g, BRAND); });
    if (document.title && document.title.indexOf("Lunar Client") >= 0) document.title = document.title.replace(/Lunar Client/g, BRAND);
  }

  // ---------------------------------------------------------------- Clientmetics capes (locker)
  // On Lunar's locker page: a button that opens the capes your Clientmetics server lets you wear,
  // and picks one, like the mod's wardrobe. Solar's engine answers /solar/clientmetics/... (see
  // ClientmeticsCapes.web); with the clientmeticsCapes module off, the button never appears.
  var CM = { on: true, seq: 0, state: null, open: false, root: null, list: null, status: null, imgs: {}, poll: 0 };

  // Everything goes in the path: Lunar's UI file handler may drop query strings.
  function cmCall(kind, id, done) {
    var name = "__solarCm" + (++CM.seq);
    var s = document.createElement("script");
    var finished = false;
    function end(data) {
      if (finished) return;
      finished = true;
      try { delete window[name]; } catch (e) { window[name] = undefined; }
      if (s.parentNode) s.parentNode.removeChild(s);
      done(data);
    }
    window[name] = end;
    s.onerror = function () { end(null); };
    s.src = kind === "pick"
      ? "/solar/clientmetics/pick/" + name + "/" + (id ? encodeURIComponent(id) : "~") + ".js"
      : "/solar/clientmetics/state/" + name + ".js";
    (document.head || document.body).appendChild(s);
    setTimeout(function () { end(null); }, 5000);
  }

  function cmEl(tag, css, text) {
    var e = document.createElement(tag);
    if (css) e.style.cssText = css;
    if (text != null) e.textContent = text;
    return e;
  }

  function cmBuild() {
    var root = cmEl("div", "position:fixed;left:24px;bottom:24px;z-index:2147483000;font-family:inherit;color:#fff;");
    root.setAttribute("data-solar", "clientmetics");
    var panel = cmEl("div", "display:none;width:372px;max-height:62vh;margin-bottom:10px;padding:14px;border-radius:12px;" +
      "background:rgba(14,16,22,0.94);border:1px solid rgba(255,255,255,0.12);box-shadow:0 10px 30px rgba(0,0,0,0.45);" +
      "flex-direction:column;gap:10px;");
    var head = cmEl("div", "display:flex;align-items:center;justify-content:space-between;");
    head.appendChild(cmEl("div", "font-weight:700;font-size:15px;letter-spacing:0.02em;", "Clientmetics capes"));
    var close = cmEl("div", "cursor:pointer;opacity:0.7;font-size:18px;line-height:18px;padding:2px 6px;", "\u00d7");
    close.onclick = function () { cmToggle(false); };
    head.appendChild(close);
    panel.appendChild(head);
    CM.status = cmEl("div", "font-size:12px;opacity:0.7;");
    panel.appendChild(CM.status);
    CM.list = cmEl("div", "display:grid;grid-template-columns:repeat(4,1fr);gap:8px;overflow-y:auto;padding-right:2px;");
    panel.appendChild(CM.list);
    var btn = cmEl("div", "display:inline-flex;align-items:center;gap:8px;cursor:pointer;padding:9px 14px;border-radius:10px;" +
      "background:rgba(14,16,22,0.88);border:1px solid rgba(255,255,255,0.14);font-weight:700;font-size:13px;", "Clientmetics capes");
    btn.onclick = function () { cmToggle(!CM.open); };
    root.appendChild(panel);
    root.appendChild(btn);
    CM.panel = panel;
    CM.root = root;
  }

  function cmToggle(open) {
    CM.open = open;
    CM.panel.style.display = open ? "flex" : "none";
    if (open) cmRefresh();
  }

  function cmRefresh() {
    cmCall("state", null, function (d) {
      if (d === null) {
        CM.status.textContent = "Solar Engine did not answer. Is the clientmeticsCapes module on?";
        return;
      }
      CM.state = d;
      cmRender();
    });
  }

  function cmPick(id) {
    if (!CM.state) return;
    CM.state.pending = id;
    cmRender();
    cmGridTick();
    cmCall("pick", id, function (d) {
      if (d && !d.error) CM.state = d;
      cmRender();
      cmGridTick();
    });
  }

  function cmStatus(d) {
    if (d.problem) return "Problem: " + d.problem;
    if (!d.running) return "Waiting for the game to show a player (open the locker preview).";
    if (!d.synced) return "Signing in to " + d.server.replace(/^https?:\/\//, "") + "\u2026";
    if (d.pending != null) return "Saving\u2026";
    if (!d.available.length) return "No capes are available to you on this server.";
    return "Pick a cape. Everyone with Clientmetics or Solar sees it.";
  }

  function cmCard(id, name, selected, swatch) {
    var card = cmEl("div", "cursor:pointer;border-radius:10px;padding:8px 4px 6px;display:flex;flex-direction:column;align-items:center;gap:6px;" +
      "background:" + (selected ? "rgba(255,140,40,0.18)" : "rgba(255,255,255,0.05)") + ";" +
      "border:2px solid " + (selected ? "#ff8c28" : "transparent") + ";");
    card.title = name;
    var canvas = cmEl("canvas", "width:40px;height:64px;image-rendering:pixelated;");
    canvas.width = 40;
    canvas.height = 64;
    card.appendChild(canvas);
    var label = cmEl("div", "font-size:11px;max-width:76px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;text-align:center;", name);
    if (swatch) label.style.borderBottom = "2px solid " + swatch;
    card.appendChild(label);
    card.onclick = function () { cmPick(id); };
    return { card: card, canvas: canvas };
  }

  function cmImage(cape) {
    var entry = CM.imgs[cape.id];
    if (entry) return entry;
    entry = CM.imgs[cape.id] = { img: new Image(), ok: false, tries: 0 };
    entry.img.onload = function () { entry.ok = true; };
    entry.img.onerror = function () {
      // Solar downloads it in the background; ask again shortly.
      if (++entry.tries < 20) setTimeout(function () { entry.img.src = "/solar/clientmetics/cape/" + cape.id + "/" + Date.now() + ".png"; }, 1500);
    };
    entry.img.src = "/solar/clientmetics/cape/" + cape.id + "/" + Date.now() + ".png";
    return entry;
  }

  // The front of the cape (the vanilla layout's 10x16 face at 1,1), current animation frame.
  function cmDraw(canvas, cape) {
    var e = cmImage(cape);
    var g = canvas.getContext("2d");
    g.clearRect(0, 0, canvas.width, canvas.height);
    if (!e.ok || !e.img.width) {
      g.fillStyle = "rgba(255,255,255,0.08)";
      g.fillRect(0, 0, canvas.width, canvas.height);
      return;
    }
    var s = e.img.width / 64, fh = e.img.width / 2;
    var frames = Math.max(1, Math.floor(e.img.height / fh));
    var f = frames > 1 ? Math.floor(Date.now() * cape.fps / 1000) % frames : 0;
    g.imageSmoothingEnabled = !!cape.smooth;
    g.drawImage(e.img, 1 * s, f * fh + 1 * s, 10 * s, 16 * s, 0, 0, canvas.width, canvas.height);
  }

  function cmRender() {
    var d = CM.state;
    if (!d || !CM.list || !CM.status) return;
    CM.status.textContent = cmStatus(d);
    var current = d.pending != null ? d.pending : (d.cape || "");
    CM.list.innerHTML = "";
    CM.cards = [];
    if (!d.synced) return;
    var none = cmCard("", "None", current === "", null);
    var g = none.canvas.getContext("2d");
    g.strokeStyle = "rgba(255,255,255,0.35)";
    g.lineWidth = 3;
    g.beginPath(); g.moveTo(8, 8); g.lineTo(32, 56); g.moveTo(32, 8); g.lineTo(8, 56); g.stroke();
    CM.list.appendChild(none.card);
    d.available.forEach(function (cape) {
      var c = cmCard(cape.id, cape.name, current === cape.id, cape.swatch);
      CM.list.appendChild(c.card);
      CM.cards.push({ canvas: c.canvas, cape: cape });
      cmDraw(c.canvas, cape);
    });
  }

  function cmTick() {
    if (!CM.open || !CM.cards) return;
    CM.cards.forEach(function (c) { cmDraw(c.canvas, c.cape); });
  }

  // ---- Cards in Lunar's own Cloaks list.
  // Solar's engine gives the locker's list component a hook (SolarHooks.solar$script): before each
  // render it passes us the list's props and Lunar's jsx(), and we may hand back props with more
  // items. In the Cloaks list we add one card per Clientmetics cape after Lunar's cloaks, styled
  // like Lunar's cards. Clicking one wears it (and clicking it again takes it off).
  // The Clientmetics icon (the mod's assets/clientmetics/icon.png, 48 px), marking its cards.
  var CM_ICON = "data:image/png;base64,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";
  var CMG = { seen: false, els: [], last: "", shown: {}, tones: {} };

  // Like the mod's wardrobe: a cape and its variants (variantOf) share one card, base first.
  // A variant whose base isn't available to you gets a card of its own.
  function cmGroups() {
    var list = CM.state && CM.state.available || [];
    var ids = {}, groups = [], byId = {};
    list.forEach(function (c) { ids[c.id] = true; });
    list.forEach(function (c) {
      if (!c.variantOf || !ids[c.variantOf]) { byId[c.id] = [c]; groups.push(byId[c.id]); }
    });
    list.forEach(function (c) {
      if (c.variantOf && byId[c.variantOf]) byId[c.variantOf].push(c);
    });
    return groups;
  }

  function cmGroup(baseId) {
    var g = cmGroups();
    for (var i = 0; i < g.length; i++) if (g[i][0].id === baseId) return g[i];
    return null;
  }

  function cmWorn() {
    var d = CM.state;
    return d ? (d.pending != null ? d.pending : (d.cape || "")) : "";
  }

  function cmIn(group, id) {
    for (var i = 0; i < group.length; i++) if (group[i].id === id) return group[i];
    return null;
  }

  // The variant a card shows: the one you wear, else the last one you chose there, else the base.
  function cmShown(group) {
    var worn = cmIn(group, cmWorn());
    if (worn) return worn;
    var key = "solarCmVariant:" + group[0].id, id = CMG.shown[group[0].id];
    if (id == null) { try { id = localStorage.getItem(key); } catch (e) {} }
    return (id && cmIn(group, id)) || group[0];
  }

  function cmChoose(group, cape) {
    CMG.shown[group[0].id] = cape.id;
    try { localStorage.setItem("solarCmVariant:" + group[0].id, cape.id); } catch (e) {}
    if (cmIn(group, cmWorn())) cmPick(cape.id); else cmGridTick();
  }

  // A dot colour per variant: its swatch, else the average colour of its front.
  function cmTone(cape) {
    if (cape.swatch) return cape.swatch;
    if (CMG.tones[cape.id]) return CMG.tones[cape.id];
    var e = cmImage(cape);
    if (!e.ok || !e.img.width) return "rgba(255,255,255,0.35)";
    try {
      var c = document.createElement("canvas"), s = e.img.width / 64;
      c.width = 10; c.height = 16;
      var g = c.getContext("2d");
      g.drawImage(e.img, s, s, 10 * s, 16 * s, 0, 0, 10, 16);
      var px = g.getImageData(0, 0, 10, 16).data, r = 0, gg = 0, b = 0, n = 0;
      for (var i = 0; i < px.length; i += 4) if (px[i + 3] > 128) { r += px[i]; gg += px[i + 1]; b += px[i + 2]; n++; }
      CMG.tones[cape.id] = n ? "rgb(" + Math.round(r / n) + "," + Math.round(gg / n) + "," + Math.round(b / n) + ")" : "#888";
    } catch (x) {
      CMG.tones[cape.id] = "#888";
    }
    return CMG.tones[cape.id];
  }

  function cmIsCloaks(props, n) {
    var k = Math.min(n, 4);
    for (var i = 0; i < k; i++) {
      var el = props.render(i);
      var c = el && el.props && el.props.cosmetic;
      if (!c || c.display !== "CLOAK") return false;
    }
    return k > 0;
  }

  function cmMount(el) {
    if (el && CMG.els.indexOf(el) < 0) CMG.els.push(el);
  }

  window.__solarGrid = function (props, jsx) {
    if (!CM.on || !props || props.name !== "COSMETIC_TAB" || typeof props.render !== "function") return null;
    CMG.seen = true;
    var d = CM.state;
    var n = props.totalItems | 0;
    if (!d || !d.synced || !d.available || !d.available.length || !n || !cmIsCloaks(props, n)) return null;
    var groups = cmGroups();
    var out = {};
    for (var k in props) out[k] = props[k];
    out.totalItems = n + groups.length;
    out.render = function (i) {
      if (i < n) return props.render(i);
      var g = groups[i - n];
      if (!g) return null;
      return jsx("div", { "data-solar-cape": g[0].id, ref: cmMount,
        style: { width: "100%", height: (props.itemHeight || 225) + "px" } });
    };
    return out;
  };

  // The locker sidebar's counts ("Cloaks (12)", and the "Cosmetics" total above it) include
  // the Clientmetics cards. Solar's engine routes each count through here.
  window.__solarCount = function (props) {
    if (!CM.on || !props || typeof props.itemCount !== "number") return null;
    var d = CM.state;
    if (!d || !d.synced || !d.available || !d.available.length) return null;
    if (!/^(cloaks?|capes?|cosmetics)$/i.test(String(props.name || "").trim())) return null;
    return props.itemCount + cmGroups().length;
  };

  function cmFill(el, group, worn) {
    var shown = cmShown(group);
    var on = !!cmIn(group, worn);
    var tones = group.length > 1 ? group.map(cmTone).join(",") : "";
    var key = group.map(function (c) { return c.id; }).join(",") + "|" + shown.id + "|" + (on ? 1 : 0) + "|" + tones;
    if (el.__solarKey === key) return;
    el.__solarKey = key;
    el.innerHTML = "";
    // Lunar's "modern" font token, as its own cosmetic cards use for names and badges.
    var col = cmEl("div", "font-family:var(--fonts-modern, 'DMSans', sans-serif, 'Noto Sans');font-style:normal;line-height:normal;position:relative;display:flex;flex-direction:column;align-items:center;gap:var(--spacings-radii-2,8px);width:100%;height:100%;");
    var card = cmEl("div", "display:flex;padding:var(--spacings-radii-2,8px);flex-direction:column;align-items:center;position:relative;" +
      "width:100%;box-sizing:border-box;border-radius:var(--spacings-radii-2,8px);cursor:pointer;" +
      "background:" + (on ? "var(--colors-accents-emerald-green-alpha-3,rgba(0,160,60,0.15))" : "var(--colors-neutrals-space-alpha-3,rgba(255,255,255,0.06))") + ";");
    card.onmouseenter = function () { card.style.outline = "2px solid " + (on ? "var(--colors-accents-emerald-green-alpha-6,rgba(0,200,80,0.4))" : "var(--colors-neutrals-space-alpha-9,rgba(255,255,255,0.4))"); };
    card.onmouseleave = function () { card.style.outline = "none"; };
    var area = cmEl("div", "display:flex;justify-content:center;align-items:center;width:100%;height:160px;");
    var canvas = cmEl("canvas", "width:70px;height:112px;image-rendering:pixelated;");
    canvas.width = 70;
    canvas.height = 112;
    area.appendChild(canvas);
    card.appendChild(area);
    var badge = cmEl("img", "position:absolute;left:6px;top:6px;width:20px;height:20px;border-radius:5px;");
    badge.src = CM_ICON;
    badge.title = "Clientmetics";
    badge.alt = "Clientmetics";
    card.appendChild(badge);
    var name = cmEl("div", "display:block;width:95%;min-width:0;text-align:center;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" +
      "font-size:14px;font-weight:500;color:var(--colors-neutrals-space-alpha-12,#eee);", group[0].name);
    if (group.length > 1) {
      // One dot per variant (top right, like Lunar's corner icons); hover shows its name below.
      var dots = cmEl("div", "position:absolute;right:6px;top:6px;display:flex;flex-direction:column;gap:5px;");
      group.forEach(function (cape) {
        var mine = cape.id === shown.id;
        var dot = cmEl("div", "width:14px;height:14px;border-radius:50%;box-sizing:border-box;cursor:pointer;background:" + cmTone(cape) + ";" +
          "border:2px solid " + (mine ? "#fff" : "rgba(255,255,255,0.25)") + ";" + (mine ? "box-shadow:0 0 0 1px rgba(0,0,0,0.6);" : ""));
        dot.title = cape.name;
        dot.onmouseenter = function () { name.textContent = cape.name; };
        dot.onmouseleave = function () { name.textContent = shown === group[0] ? group[0].name : group[0].name + " \u00b7 " + shown.name; };
        dot.onclick = function (ev) { ev.stopPropagation(); cmChoose(group, cape); };
        dots.appendChild(dot);
      });
      card.appendChild(dots);
      if (shown !== group[0]) name.textContent = group[0].name + " \u00b7 " + shown.name;
    }
    if (on) {
      card.appendChild(cmEl("div", "position:absolute;left:0;right:0;bottom:0;display:flex;justify-content:center;align-items:center;" +
        "padding:var(--spacings-radii-1,4px) var(--spacings-radii-2,8px);border-radius:0 0 8px 8px;background:rgba(0,100,0,0.7);" +
        "color:var(--colors-accents-emerald-green-11,#5ee08a);font-size:12px;font-weight:500;", "\u2714 Equipped"));
    }
    col.appendChild(card);
    col.appendChild(name);
    el.appendChild(col);
    el.__solarCanvas = canvas;
    el.__solarShown = shown;
    card.onclick = function (ev) {
      ev.stopPropagation();
      cmPick(on ? "" : shown.id);
    };
    card.ondblclick = function (ev) { ev.stopPropagation(); };
  }

  function cmGridTick() {
    var worn = cmWorn();
    CMG.els = CMG.els.filter(function (el) { return document.body.contains(el); });
    CMG.els.forEach(function (el) {
      var group = cmGroup(el.getAttribute("data-solar-cape"));
      if (!group) return;
      cmFill(el, group, worn);
      if (el.__solarCanvas) cmDraw(el.__solarCanvas, el.__solarShown);
    });
  }

  // The list only asks us for more items when it renders. When the capes arrive after it did,
  // a one-pixel resize makes it render again.
  function cmNudge() {
    var d = CM.state;
    var sig = d && d.synced ? d.available.map(function (c) { return c.id; }).join(",") : "";
    if (sig === CMG.last) return;
    CMG.last = sig;
    var grid = null;
    var all = document.querySelectorAll("div");
    for (var i = 0; i < all.length && !grid; i++) {
      var st = all[i].style;
      if (st && st.display === "grid" && st.position === "absolute" && /translateY/.test(st.transform || "")) grid = all[i];
    }
    var box = grid && grid.parentNode && grid.parentNode.parentNode;
    if (!box || !box.style) return;
    var w = box.style.width;
    box.style.width = "calc(100% - 1px)";
    setTimeout(function () { box.style.width = w; }, 60);
  }

  function locker() {
    if (!CM.on) return;
    var inLocker = /locker/i.test((location.pathname || "") + (location.hash || "")) || byText(/^Your Loadout$/).length > 0;
    if (inLocker && !CM.root) {
      cmBuild();
      cmCall("state", null, function (d) {
        if (d === null || !CM.root) return;
        CM.state = d;
        cmNudge();
        // The floating button is only a fallback, for when the list hook isn't there.
        setTimeout(function () {
          if (CM.root && !CMG.seen && !CM.root.parentNode) document.body.appendChild(CM.root);
        }, 3000);
      });
      CM.poll = setInterval(function () {
        cmCall("state", null, function (d) {
          if (!d || !CM.root) return;
          CM.state = d;
          if (CM.open) cmRender();
          cmNudge();
        });
      }, 2500);
      CM.anim = setInterval(function () { cmTick(); cmGridTick(); }, 100);
    } else if (!inLocker && CM.root) {
      if (CM.root.parentNode) CM.root.parentNode.removeChild(CM.root);
      clearInterval(CM.poll);
      clearInterval(CM.anim);
      CM.root = null;
      CM.open = false;
      CM.cards = null;
    }
  }

  // ---------------------------------------------------------------- accent colour (optional)
  function hexRgb(hex) {
    var h = String(hex || "").replace("#", "");
    if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
    if (!/^[0-9a-f]{6}$/i.test(h)) return null;
    return [parseInt(h.slice(0, 2), 16), parseInt(h.slice(2, 4), 16), parseInt(h.slice(4, 6), 16)];
  }

  function mix(rgb, target, t) {
    var r = Math.round(rgb[0] + (target[0] - rgb[0]) * t);
    var g = Math.round(rgb[1] + (target[1] - rgb[1]) * t);
    var b = Math.round(rgb[2] + (target[2] - rgb[2]) * t);
    return "rgb(" + r + "," + g + "," + b + ")";
  }

  // Mirrors the steps of Lunar's 12-shade sky-blue palette and its alpha variants.
  function accentPalette(hex) {
    var c = hexRgb(hex);
    if (!c) return null;
    var black = [0, 0, 0], white = [255, 255, 255];
    var shade = {
      1: [black, 0.88], 2: [black, 0.84], 3: [black, 0.72], 4: [black, 0.64],
      5: [black, 0.56], 6: [black, 0.48], 7: [black, 0.40], 8: [black, 0.30],
      9: [white, 0], 10: [black, 0.06], 11: [white, 0.12], 12: [white, 0.72]
    };
    var alpha = { 1: 0.02, 2: 0.04, 3: 0.16, 4: 0.24, 5: 0.32, 6: 0.40, 7: 0.51, 8: 0.65, 9: 1, 10: 0.94, 11: 1, 12: 1 };
    var out = {};
    Object.keys(shade).forEach(function (n) {
      out[n] = mix(c, shade[n][0], shade[n][1]);
      out["alpha-" + n] = (n === "9" || n === "11" || n === "12")
        ? out[n]
        : "rgba(" + c[0] + " " + c[1] + " " + c[2] + " / " + alpha[n] + ")";
    });
    return out;
  }

  var accentStyle = null;
  function applyAccent() {
    if (!ACCENT) return;
    if (accentStyle && accentStyle.parentNode) return;
    var palette = accentPalette(ACCENT);
    if (!palette) return;
    var css = ":root{";
    Object.keys(palette).forEach(function (k) {
      css += "--colors-accents-sky-blue-" + k + ":" + palette[k] + " !important;";
    });
    css += "}";
    accentStyle = document.createElement("style");
    accentStyle.setAttribute("data-solar-accent", "1");
    accentStyle.textContent = css;
    (document.head || document.body).appendChild(accentStyle);
  }

  // ---------------------------------------------------------------- custom main-menu background (optional)
  function swapBackground() {
    if (!BACKGROUND) return;
    var vw = window.innerWidth || 1, vh = window.innerHeight || 1;
    var imgs = document.body.getElementsByTagName("img");
    for (var i = 0; i < imgs.length; i++) {
      var img = imgs[i];
      if (img.getAttribute("data-solar-bg")) continue;
      var src = img.getAttribute("src") || "";
      var r = img.getBoundingClientRect();
      var isBg = /(^|\/)bg\.png(\?.*)?$/i.test(src) || (r.width >= vw * 0.9 && r.height >= vh * 0.9);
      if (!isBg) continue;
      var original = src;
      img.setAttribute("data-solar-bg", "1");
      img.style.setProperty("object-fit", "cover", "important");
      img.style.setProperty("object-position", "center", "important");
      img.onerror = function () {
        this.onerror = null;
        this.removeAttribute("data-solar-bg");
        this.setAttribute("src", original);
      };
      img.setAttribute("src", BACKGROUND);
    }
  }

  // ---------------------------------------------------------------- promo tags / upsells
  function promoBadges() {
    if (!HIDE.promoBadges) return;
    byText(/^(new!?|hot!?|sale!?|free|deal|bonus|limited(?:[- ]time)?|\d+%\s*off|save \d+%)$/i).forEach(function (el) {
      var r = el.getBoundingClientRect();
      // only badge-sized text; never hide a button or a card heading
      if (r.width > 0 && r.width <= 140 && r.height > 0 && r.height <= 40) hide(pill(el));
    });
  }

  function lunarPlus() {
    if (!HIDE.lunarPlus) return;
    byText(/(get|upgrade to|try|unlock|subscribe to)\s+lunar\+/i).forEach(function (el) {
      hide(widget(el, 0.55, 0.5));
    });
  }

  function run() {
    if (!document.body) return;
    rebrand();
    locker();
    applyAccent();
    swapLogo();
    addTitle();
    swapBackground();
    if (HIDE.giftGauntlet) {
      byText(/^(Gift Gauntlet|Enter the Gauntlet)$/i).forEach(function (el) {
        hide(widget(el, 0.42, 0.6));
      });
    }
    if (HIDE.giftsPill) {
      byText(/^\d[\d,.]*\s*gifts?$/i).forEach(function (el) { hide(pill(el)); });
    }
    if (HIDE.coinsPill) coinsPill();
    promoBadges();
    lunarPlus();
    lift();
  }

  var pending = false;
  function schedule() {
    if (pending) return;
    pending = true;
    setTimeout(function () { pending = false; try { run(); } catch (e) {} }, 50);
  }

  function start() {
    schedule();
    new MutationObserver(schedule).observe(document.body, { childList: true, subtree: true, characterData: true });
    window.addEventListener("resize", schedule);
    setInterval(function () { try { locker(); } catch (e) {} }, 1000); // route changes need not touch the DOM
    // Have the capes ready before the locker opens, for its list and counts. Solar signs in
    // when it first sees a player, so ask again until it has.
    (function early(tries) {
      cmCall("state", null, function (d) {
        if (d && !CM.state) CM.state = d;
        else if (d && CM.state && !CM.state.synced) CM.state = d;
        if (d && !d.synced && tries < 20) setTimeout(function () { early(tries + 1); }, 3000);
      });
    })(0);
  }
  if (document.body) start(); else document.addEventListener("DOMContentLoaded", start);
})();

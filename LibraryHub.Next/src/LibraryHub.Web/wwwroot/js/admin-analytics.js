(() => {
  const dataEl = document.querySelector("#admin-analytics-data");
  if (!dataEl) return;
  let data;
  try {
    data = JSON.parse(dataEl.textContent || "{}");
  } catch {
    return;
  }

  const fmtVnd = (n) => `${Math.round(Number(n) || 0).toLocaleString("vi-VN")}đ`;
  const svgNs = "http://www.w3.org/2000/svg";
  const el = (tag, attrs = {}, text) => {
    const node = document.createElementNS(svgNs, tag);
    for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, String(v));
    if (text !== undefined) node.textContent = text;
    return node;
  };

  function renderTrendChart() {
    const host = document.querySelector("#chart-circulation-trend");
    if (!host) return;
    const points = Array.isArray(data.trend) ? data.trend : [];
    if (!points.length) {
      host.innerHTML = `<p class="empty-inline">Chưa có dữ liệu lưu thông trong khoảng thời gian đã chọn.</p>`;
      return;
    }

    const W = 760, H = 250;
    const padL = 36, padR = 16, padT = 18, padB = 38;
    const plotW = W - padL - padR;
    const plotH = H - padT - padB;
    const maxVal = Math.max(4, ...points.flatMap((p) => [Number(p.borrows) || 0, Number(p.returns) || 0]));
    const niceMax = Math.ceil(maxVal / 2) * 2;

    const svg = el("svg", { viewBox: `0 0 ${W} ${H}`, class: "analytics-svg", role: "img" });
    const ticks = 4;
    for (let i = 0; i <= ticks; i++) {
      const val = Math.round((niceMax / ticks) * i);
      const y = padT + plotH - (plotH * i) / ticks;
      svg.append(el("line", { x1: padL, y1: y, x2: W - padR, y2: y, class: "chart-grid-line" }));
      svg.append(el("text", { x: padL - 8, y: y + 4, "text-anchor": "end", class: "chart-axis-text" }, String(val)));
    }

    const slotW = plotW / points.length;
    const barW = Math.max(4, Math.min(18, slotW * 0.34));
    const labelEvery = points.length > 16 ? Math.ceil(points.length / 10) : 1;

    const tooltip = document.createElement("div");
    tooltip.className = "chart-tooltip";
    tooltip.hidden = true;

    points.forEach((p, idx) => {
      const cx = padL + slotW * idx + slotW / 2;
      const bVal = Number(p.borrows) || 0;
      const rVal = Number(p.returns) || 0;
      const bH = (bVal / niceMax) * plotH;
      const rH = (rVal / niceMax) * plotH;

      const g = el("g", { class: "chart-bar-group" });
      const bRect = el("rect", {
        x: cx - barW - 1,
        y: padT + plotH - bH,
        width: barW,
        height: Math.max(bVal > 0 ? 3 : 0, bH),
        rx: 2,
        class: "bar-borrow"
      });
      const rRect = el("rect", {
        x: cx + 1,
        y: padT + plotH - rH,
        width: barW,
        height: Math.max(rVal > 0 ? 3 : 0, rH),
        rx: 2,
        class: "bar-return"
      });
      const hit = el("rect", {
        x: padL + slotW * idx,
        y: padT,
        width: slotW,
        height: plotH,
        fill: "transparent",
        class: "chart-hit"
      });
      hit.addEventListener("mouseenter", () => {
        tooltip.innerHTML = `<strong>${p.label}</strong><span>Mượn: ${bVal} phiếu · Trả: ${rVal} phiếu</span>`;
        tooltip.hidden = false;
      });
      hit.addEventListener("mousemove", (ev) => {
        const rect = host.getBoundingClientRect();
        tooltip.style.left = `${Math.min(rect.width - 170, Math.max(8, ev.clientX - rect.left + 12))}px`;
        tooltip.style.top = `${Math.max(4, ev.clientY - rect.top - 48)}px`;
      });
      hit.addEventListener("mouseleave", () => { tooltip.hidden = true; });

      g.append(bRect, rRect, hit);
      svg.append(g);

      if (idx % labelEvery === 0 || idx === points.length - 1) {
        svg.append(el("text", { x: cx, y: H - 12, "text-anchor": "middle", class: "chart-axis-text" }, p.label));
      }
    });

    host.replaceChildren(svg, tooltip);
  }

  function renderCategoryDonut() {
    const host = document.querySelector("#chart-category-donut");
    if (!host) return;
    const rows = Array.isArray(data.categories) ? data.categories.filter((r) => (Number(r.borrowCount) || 0) > 0) : [];
    if (!rows.length) {
      host.innerHTML = `<p class="empty-inline">Chưa có dữ liệu mượn theo thể loại.</p>`;
      return;
    }

    const palette = ["#1a3024", "#c49a52", "#3b7a62", "#8c6239", "#4f7fa3", "#9b5d56"];
    const total = rows.reduce((acc, r) => acc + Number(r.borrowCount), 0);
    const size = 180, r = 64, cx = 90, cy = 90;
    const circum = 2 * Math.PI * r;

    const svg = el("svg", { viewBox: `0 0 ${size} ${size}`, class: "donut-svg", role: "img" });
    let offset = 0;
    rows.forEach((row, idx) => {
      const value = Number(row.borrowCount);
      const frac = value / total;
      const dash = frac * circum;
      const seg = el("circle", {
        cx, cy, r,
        fill: "none",
        stroke: palette[idx % palette.length],
        "stroke-width": 24,
        "stroke-dasharray": `${dash} ${circum - dash}`,
        "stroke-dashoffset": -offset,
        transform: `rotate(-90 ${cx} ${cy})`
      });
      const title = el("title", {}, `${row.categoryName}: ${value} lượt (${Math.round(frac * 100)}%)`);
      seg.append(title);
      svg.append(seg);
      offset += dash;
    });

    svg.append(el("text", { x: cx, y: cy - 2, "text-anchor": "middle", class: "donut-total-num" }, String(total)));
    svg.append(el("text", { x: cx, y: cy + 16, "text-anchor": "middle", class: "donut-total-label" }, "cuốn mượn"));

    const legend = document.createElement("ul");
    legend.className = "donut-legend";
    rows.forEach((row, idx) => {
      const value = Number(row.borrowCount);
      const pct = Math.round((value / total) * 100);
      const li = document.createElement("li");
      li.innerHTML = `<i style="background:${palette[idx % palette.length]}"></i><span>${row.categoryName}</span><strong>${value} (${pct}%)</strong>`;
      legend.append(li);
    });

    const wrap = document.createElement("div");
    wrap.className = "donut-layout";
    wrap.append(svg, legend);
    host.replaceChildren(wrap);
  }

  function renderFineBreakdown() {
    const host = document.querySelector("#chart-fine-breakdown");
    if (!host) return;
    const rows = Array.isArray(data.fines) ? data.fines : [];
    if (!rows.length) {
      host.innerHTML = `<p class="empty-inline">Chưa phát sinh khoản phạt nào trong hệ thống.</p>`;
      return;
    }
    const maxAmount = Math.max(1, ...rows.map((r) => Number(r.totalAmount) || 0));
    const list = document.createElement("div");
    list.className = "hbar-list";
    rows.forEach((r) => {
      const total = Number(r.totalAmount) || 0;
      const paid = Number(r.paidAmount) || 0;
      const totalPct = Math.max(4, Math.round((total / maxAmount) * 100));
      const paidPct = total > 0 ? Math.round((paid / total) * 100) : 0;
      const item = document.createElement("div");
      item.className = "hbar-row";
      item.innerHTML = `
        <div class="hbar-meta">
          <strong>${r.label} <small>(${r.count} khoản)</small></strong>
          <span>${fmtVnd(paid)} / ${fmtVnd(total)}</span>
        </div>
        <div class="hbar-track" title="Đã thu ${paidPct}%">
          <div class="hbar-total" style="width:${totalPct}%">
            <div class="hbar-paid" style="width:${paidPct}%"></div>
          </div>
        </div>`;
      list.append(item);
    });
    host.replaceChildren(list);
  }

  function renderInventoryHealth() {
    const host = document.querySelector("#chart-inventory-health");
    if (!host) return;
    const inv = data.inventory || { available: 0, outOfStock: 0, maintenance: 0, discontinued: 0 };
    const segments = [
      { label: "Đang sẵn sàng", value: Number(inv.available) || 0, color: "#2d7a53" },
      { label: "Hết bản khả dụng", value: Number(inv.outOfStock) || 0, color: "#c49a52" },
      { label: "Đang bảo trì", value: Number(inv.maintenance) || 0, color: "#4f7fa3" },
      { label: "Ngừng / lưu trữ", value: Number(inv.discontinued) || 0, color: "#b84a45" }
    ];
    const total = segments.reduce((a, s) => a + s.value, 0);
    if (!total) {
      host.innerHTML = `<p class="empty-inline">Kho sách đang trống.</p>`;
      return;
    }

    const bar = document.createElement("div");
    bar.className = "stacked-bar";
    segments.forEach((s) => {
      if (s.value <= 0) return;
      const seg = document.createElement("div");
      seg.style.width = `${(s.value / total) * 100}%`;
      seg.style.background = s.color;
      seg.title = `${s.label}: ${s.value} đầu sách (${Math.round((s.value / total) * 100)}%)`;
      bar.append(seg);
    });

    const grid = document.createElement("div");
    grid.className = "inventory-stat-grid";
    segments.forEach((s) => {
      const pct = Math.round((s.value / total) * 100);
      const card = document.createElement("div");
      card.className = "inventory-stat-item";
      card.innerHTML = `<i style="background:${s.color}"></i><div><strong>${s.value}</strong><span>${s.label} (${pct}%)</span></div>`;
      grid.append(card);
    });

    const wrap = document.createElement("div");
    wrap.className = "inventory-health-wrap";
    wrap.append(bar, grid);
    host.replaceChildren(wrap);
  }

  renderTrendChart();
  renderCategoryDonut();
  renderFineBreakdown();
  renderInventoryHealth();
})();

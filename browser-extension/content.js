(() => {
  const interactive = Array.from(
    document.querySelectorAll("a, button, input, textarea, select, [role='button'], [role='link']")
  )
    .slice(0, 120)
    .map((el, idx) => {
      const r = el.getBoundingClientRect();
      return {
        ref: `e${idx + 1}`,
        tag: el.tagName.toLowerCase(),
        text: (el.innerText || el.getAttribute("aria-label") || el.getAttribute("placeholder") || "").trim().slice(0, 80),
        visible: r.width > 0 && r.height > 0,
        rect: { x: Math.round(r.x), y: Math.round(r.y), w: Math.round(r.width), h: Math.round(r.height) }
      };
    })
    .filter((item) => item.visible);

  return {
    title: document.title,
    url: location.href,
    textPreview: (document.body?.innerText || "").slice(0, 2500),
    elements: interactive
  };
})();

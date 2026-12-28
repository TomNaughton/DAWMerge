// Decorative line art and a synthetic vocal clip, drawn at the display's resolution.
function drawWaves(ctx, width, height) {
  const reach = width <= 760 ? width * 0.16 : Math.min(width * 0.31, 680);
  const amplitude = Math.min(height * 0.37, width * 0.12);
  for (const side of [1, -1]) {
    ctx.save();
    if (side < 0) {
      ctx.translate(width, 0);
      ctx.scale(-1, 1);
    }
    const fade = ctx.createLinearGradient(0, 0, reach, 0);
    const color = side > 0 ? '167, 122, 255' : '60, 239, 199';
    fade.addColorStop(0, 'rgba(' + color + ', .8)');
    fade.addColorStop(0.55, 'rgba(' + color + ', .26)');
    fade.addColorStop(1, 'rgba(' + color + ', 0)');
    ctx.strokeStyle = fade;
    ctx.lineWidth = 0.85;
    for (let line = 0; line < 48; line++) {
      const t = line / 47;
      ctx.beginPath();
      for (let x = 0; x <= reach; x += 2) {
        const u = x / reach;
        const y = Math.sin(9 * u + 3 * t + side * 0.55) * 0.56
          + Math.cos(6 * u - 4 * t) * 0.28 + t * 0.48;
        ctx.lineTo(x, height * 0.64 + y * amplitude * (1 - u));
      }
      ctx.stroke();
    }
    ctx.restore();
  }
}

function drawClip(ctx, width, height, volume) {
  const bars = Math.floor(width / 2);
  for (let i = 0; i < bars; i++) {
    const t = i / bars;
    const envelope = 0.1 + 0.9 * Math.abs(Math.sin(12 * t) * Math.cos(5 * t + 1));
    const level = envelope * (0.6 + 0.4 * Math.sin(i * 78.27 + Math.sin(i)));
    const size = Math.max(1, height * volume * level);
    ctx.fillRect(i * 2, (height - size) / 2, 1.4, size);
  }
}

const observer = new ResizeObserver(entries => {
  for (const { target, contentRect } of entries) {
    const { width, height } = contentRect;
    const scale = window.devicePixelRatio;
    target.width = Math.round(width * scale);
    target.height = Math.round(height * scale);
    const ctx = target.getContext('2d');
    ctx.scale(scale, scale);
    if (target.id === 'waves') {
      drawWaves(ctx, width, height);
    } else {
      ctx.fillStyle = getComputedStyle(target).color;
      const volume = target.closest('.other') ? 0.46 : target.closest('.conflict') ? 1 : 0.74;
      drawClip(ctx, width, height, volume);
    }
  }
});

document.querySelectorAll('canvas').forEach(canvas => observer.observe(canvas));

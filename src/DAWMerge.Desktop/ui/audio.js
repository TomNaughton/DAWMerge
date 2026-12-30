"use strict";
(() => {
  let context, analyser, duration = 0, offset = 0, started = 0, generation = 0;
  let tracks = [], playing = [], frame, spectrum;
  let playAttempt = 0;
  const scope = $("scope"), ctx = scope.getContext("2d");
  const colors = ["#ba9aff", "#62d8ff"];
  let first = 0, last = 0;
  const region = () => {
    if (!duration) return;
    const a = Number($("from").value), b = Number($("to").value);
    if (!(a >= 0 && a < b && b <= duration + 0.0005)) {
      $("from").value = first; $("to").value = last;
      return failed(Error("Select a time range inside the renders."));
    }
    const resume = playing.length > 0;
    stop();
    first = a; last = Math.min(b,duration);
    if (offset < first || offset >= last) offset = first;
    $("metrics").replaceChildren();
    $("scrub").value = offset;
    draw(offset);
    if (resume) start();
  };
  $("markIn").onclick = () => { $("from").value = position().toFixed(3); region(); };
  $("markOut").onclick = () => { $("to").value = position().toFixed(3); region(); };
  $("resetRange").onclick = () => { $("from").value = 0; $("to").value = duration; region(); };
  $("from").onchange = $("to").onchange = region;
  $("waveLayout").onchange = () => draw(position());
  function position() {
    const t = offset + (playing.length ? Math.max(0, context.currentTime - started) : 0);
    if (!playing.length) return offset;
    return $("loop").checked && last > first ? first + (t-first) % (last-first) : Math.min(last, t);
  }
  function stop() {
    playAttempt++;
    offset = position();
    for (const {node, gain} of playing) {
      node.stop(); node.disconnect(); gain.disconnect();
    }
    playing = [];
    cancelAnimationFrame(frame);
    $("spectrum").getContext("2d").clearRect(0,0,1200,100);
    $("play").textContent = "Play";
  }
  window.stopMonitor = stop;
  function releaseOutput() {
    stop();
    const previous = context;
    context = analyser = spectrum = null;
    if (previous && previous.state !== "closed") previous.close().catch(() => {});
  }
  navigator.mediaDevices?.addEventListener("devicechange", () => {
    if (!context) return;
    releaseOutput();
    status("Audio devices changed. Press Play to reconnect to the system output.");
  });
  function adjust() {
    const side = $("source").selectedIndex;
    playing.forEach(({gain}, i) => {
      const volume = side === 2 ? (i ? -0.5 : 0.5) : Number(side === i);
      gain.gain.setTargetAtTime(volume, context.currentTime, 0.004);
    });
  }
  function start() {
    if (!duration) return;
    if (offset < first || offset >= last) offset = first;
    started = context.currentTime + 0.015;
    playing = tracks.map(buffer => {
      const node = context.createBufferSource(), gain = context.createGain();
      node.buffer = buffer;
      node.loop = $("loop").checked;
      node.loopStart = first; node.loopEnd = last;
      gain.gain.value = 0;
      node.connect(gain).connect(analyser);
      node.start(started, offset);
      if (!node.loop) node.stop(started + last - offset);
      return {node, gain};
    });
    adjust();
    $("play").textContent = "Pause";
    animate();
  }
  const bins = 8192;
  function peaks(track) {
    const points = new Float32Array(bins);
    for (let c = 0; c < track.numberOfChannels; c++) {
      const samples = track.getChannelData(c);
      for (let i = 0; i < samples.length; i++) {
        const j = Math.floor(i * bins / samples.length);
        points[j] = Math.max(points[j], Math.abs(samples[i]));
      }
    }
    return points;
  }
  let envelopes = [];
  function draw(time) {
    ctx.clearRect(0,0,scope.width,scope.height);
    if (!duration) return;
    const zoom = Number($("zoom").value);
    const begin = Math.min(1 - 1/zoom, Math.max(0, time/duration - 0.5/zoom));
    ctx.fillStyle = "#62f2c20d";
    ctx.fillRect((first/duration-begin)*zoom*scope.width,0,(last-first)/duration*zoom*scope.width,scope.height);
    envelopes.forEach((points,i) => {
      ctx.strokeStyle = colors[i]; ctx.globalAlpha = 0.72;
      ctx.beginPath();
      for (let x = 0; x < scope.width; x++) {
        const idx = (begin + x / (scope.width * zoom)) * bins;
        let height = 1;
        for (let j = Math.floor(idx); j < idx + bins / (scope.width * zoom) && j < bins; j++)
          height = Math.max(height, points[j] * 100);
        const split = $("waveLayout").selectedIndex;
        const center = split ? 53+i*104 : 105;
        if (split) height *= 0.5;
        ctx.moveTo(x, center-height); ctx.lineTo(x, center+height);
      }
      ctx.stroke();
    });
    ctx.globalAlpha = 1; ctx.fillStyle = "white";
    ctx.fillRect((time/duration-begin)*zoom*scope.width, 0, 3, scope.height);
    $("time").textContent = time.toFixed(2) + " / " + duration.toFixed(2) + " s";
  }
  function animate() {
    const t = position();
    $("scrub").value = t;
    draw(t);
    analyser.getByteFrequencyData(spectrum);
    const graph = $("spectrum").getContext("2d");
    graph.clearRect(0,0,1200,100);
    graph.fillStyle = "#62f2c2";
    spectrum.forEach((x,i) => graph.fillRect(i * 1200 / spectrum.length,100,1.8,-x/2.55));
    if (t >= last) stop();
    else frame = requestAnimationFrame(animate);
  }
  async function load() {
    const run = ++generation;
    stop(); duration = offset = first = last = 0; draw(0);
    tracks = []; envelopes = [];
    $("time").textContent = "0.00 s";
    $("from").value = $("to").value = $("scrub").value = 0;
    $("metrics").replaceChildren();
    $("play").disabled = $("measure").disabled = true;
    const files = [$("a").files[0], $("b").files[0]];
    $("audioInfo").textContent = "Select two WAV files with matching duration and channel count.";
    if (!files.every(Boolean)) return;
    try {
      // Decoding and measurements must work with no sound card or playback permission.
      const decoder = new OfflineAudioContext(2, 1, 48000);
      const decoded = await Promise.all(files.map(async f => decoder.decodeAudioData(await f.arrayBuffer())));
      if (run !== generation) return;
      if (decoded[0].length !== decoded[1].length || decoded[0].numberOfChannels !== decoded[1].numberOfChannels)
        throw Error("Channel counts or durations differ. Choose aligned renders for comparison.");
      tracks = decoded;
      envelopes = tracks.map(peaks);
      duration = tracks[0].duration;
      last = duration;
      $("from").value = 0; $("to").value = duration;
      $("scrub").max = duration; $("scrub").value = 0;
      const levels = envelopes.map(p => (20*Math.log10(Math.max(...p))).toFixed(1));
      $("audioInfo").textContent = "Analysis at " + decoder.sampleRate + " Hz · Peaks " + levels.join(" / ") +
        " dBFS · Difference attenuated by 6 dB";
      $("play").disabled = $("measure").disabled = false;
      draw(0);
    } catch (e) { if (run === generation) $("audioInfo").textContent = e.message; }
  }
  $("a").onchange = $("b").onchange = load;
  window.openClips = async files => {
    for (let i=0;i<2;i++) {
      const source = new DataTransfer();
      source.items.add(files[i]);
      $(i ? "b":"a").files = source.files;
    }
    $("source").selectedIndex = 0;
    navigate("audio");
    await load();
  };
  $("play").onclick = async () => {
    if (playing.length) return stop();
    const attempt = ++playAttempt;
    let timeout;
    try {
      if (!context || context.state === "closed") {
        context = new AudioContext();
        analyser = context.createAnalyser();
        analyser.fftSize = 1024;
        spectrum = new Uint8Array(analyser.frequencyBinCount);
        analyser.connect(context.destination);
        context.onstatechange = event => {
          if (event.target === context && playing.length && context.state !== "running") {
            releaseOutput();
            status("Playback interrupted. Check the system output and press Play to reconnect.", true);
          }
        };
      }
      await Promise.race([context.resume(), new Promise((_,reject) => {
        timeout = setTimeout(() => reject(Error("Output timed out.")), 5000);
      })]);
      if (attempt !== playAttempt) return;
      if (context.state !== "running") throw Error("Output unavailable.");
      start();
    } catch (error) {
      if (attempt !== playAttempt) return;
      releaseOutput();
      status("Playback unavailable. Check the system output and retry. Analysis is still available. " + error.message, true);
    } finally { clearTimeout(timeout); }
  };
  $("source").onchange = adjust;
  $("loop").onchange = () => { if (playing.length) {stop(); start();} };
  $("zoom").onchange = () => draw(position());
  $("scrub").oninput = () => {
    const resume = playing.length;
    stop(); offset = Number($("scrub").value);
    draw(offset);
    if (resume) start();
  };
  $("measure").onclick = async () => {
    const rate = tracks[0].sampleRate, channels = tracks[0].numberOfChannels;
    const startFrame = Math.round(first*rate), endFrame = Math.round(last*rate);
    const count = (endFrame-startFrame)*channels;
    if (count < 1 || count > 2500000) throw Error("Select up to " + Math.floor(2500000/rate/channels) + " seconds for detailed analysis.");
    const pcm = track => {
      const samples = new Float32Array(count);
      for (let ch=0;ch<channels;ch++) {
        const data = track.getChannelData(ch);
        for (let i=startFrame;i<endFrame;i++) samples[(i-startFrame)*channels+ch] = data[i];
      }
      const bytes = new Uint8Array(samples.buffer);
      let text = "";
      for (let i=0;i<bytes.length;i+=16384) text += String.fromCharCode(...bytes.subarray(i,i+16384));
      return btoa(text);
    };
    const version = generation;
    const data = await request("measure",{rate,channels,a:pcm(tracks[0]),b:pcm(tracks[1])});
    if (version !== generation || startFrame !== Math.round(first*rate) || endFrame !== Math.round(last*rate)) return;
    const n = x => Number.isFinite(x) ? x.toFixed(2) : "—";
    const loudness = x => x.gatedToSilence ? "below gate" : n(x.integratedLufs) + " LUFS";
    const test = data.nullTest;
    const info = element("details");
    info.append(element("summary","Band energies, clipping and dropout evidence"),element("pre",pretty(data)));
    $("metrics").replaceChildren(element("h2",data.classification),
      element("p","A · "+loudness(data.referenceLoudness)+"   /   B · "+loudness(data.candidateLoudness)),
      element("p",test.isIncomparable ? test.incomparableReason :
        "Residual "+n(test.residualRmsDbfs)+" dBFS · Correlation "+n(test.correlation)+" · Offset "+test.lagFrames+
        " frames · Gain "+n(test.gainDb)+" dB · "+(test.polarityInverted ? "Inverted polarity" : "Normal polarity")),info);
  };
})();

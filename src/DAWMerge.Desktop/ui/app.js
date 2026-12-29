"use strict";
const $ = id => document.getElementById(id);
function element(tag, text = "", className = "") {
  const node = document.createElement(tag);
  node.textContent = text;
  node.className = className;
  return node;
}
function button(title, action, className = "") {
  const b = element("button", title, className);
  b.type = "button";
  b.onclick = action;
  return b;
}
function status(value, error = false) {
  $("status").textContent = value;
  $("status").classList.toggle("error", error);
}
function failed(e) { status(e.message, true); }
function approve(message, notice = false) {
  const dialog = element("dialog");
  dialog.setAttribute("aria-label", notice ? "DAWMerge" : "Confirm action");
  const actions = element("div", "", "row");
  if (!notice) actions.append(button("Cancel", () => dialog.close("cancel")));
  actions.append(button(notice ? "OK" : "Confirm", () => dialog.close("yes"), "primary"));
  dialog.append(element("pre", message), actions);
  document.body.append(dialog);
  return new Promise(resolve => {
    dialog.onclose = () => {
      dialog.remove();
      resolve(dialog.returnValue === "yes");
    };
    dialog.showModal();
  });
}
window.addEventListener("unhandledrejection", e => failed(e.reason));
const pretty = value => JSON.stringify(value, null, 2);
let pending, home, pro = false, session, current, page = 0;
function send(message) {
  const bridge = window.chrome?.webview || window.webkit?.messageHandlers?.desktop;
  if (!bridge) throw Error("The desktop window could not connect to DAWMerge.");
  bridge.postMessage(capability + JSON.stringify(message));
}
window["receive"+capability] = response => {
  if (!pending) return;
  const job = pending;
  pending = null;
  if (response.error) job.reject(Error(response.error));
  else job.resolve(response.data);
};
const choices = new Map(), historyStack = [];
let audit = [], revision = 0;
let dirty = false, confirmingClose = false;
function markReview(value) {
  dirty = value;
  send({action:value ? "dirty" : "clean"});
}
window.requestClose = async () => {
  if (confirmingClose) return;
  confirmingClose = true;
  try {
    if (pending) {
      await approve("An operation is in progress. Let it finish or cancel it before closing DAWMerge.", true);
      return;
    }
    if (!dirty || await approve("Close DAWMerge and discard unsaved decisions? Choose Cancel to save your review first."))
      send({action:"close"});
  } finally { confirmingClose = false; }
};
function request(action, params = {}) {
  if (pending) throw Error("Wait for the current operation to finish.");
  const timer = setTimeout(() => {
    $("activity").textContent = ({review:"Comparing projects",save:"Checking and saving",previewShare:"Checking revisions and audio",publish:"Rechecking and sharing",vcs:params.name?.split(" | ")[0]})[action] || "Working…";
    $("stop").disabled = false;
    $("progressDialog").showModal();
  },600);
  return new Promise((resolve, reject) => {
    pending = {resolve, reject};
    try { send({action, ...params}); }
    catch (e) { pending = null; reject(e); }
  }).finally(() => {
    clearTimeout(timer);
    $("progressDialog").close();
  });
}
$("stop").onclick = () => {
  if (!pending) return;
  $("stop").disabled = true;
  $("activity").textContent = "Stopping safely…";
  send({action:"cancel"});
};
$("progressDialog").oncancel = e => {e.preventDefault(); $("stop").click();};
function navigate(id) {
  document.querySelectorAll("section").forEach(s => s.hidden = s.id !== id);
  document.querySelectorAll("nav button").forEach(b => {
    if (b.dataset.page === id) b.setAttribute("aria-current", "page");
    else b.removeAttribute("aria-current");
  });
  $("result").hidden = true;
  if (id !== "audio") window.stopMonitor?.();
  window.scrollTo(0, 0);
}
document.querySelectorAll("[data-page]").forEach(b => b.onclick = () => navigate(b.dataset.page));
for (const id of ["guided", "professional"]) {
  $(id).onclick = () => {
    pro = id === "professional";
    $("guided").setAttribute("aria-pressed", !pro);
    $("professional").setAttribute("aria-pressed", pro);
    if (session) selectRow(current);
  };
}

function pathField(parent, id, title, folder = false, color = "", audio = false) {
  const row = element("div", "", "path"), input = element("input");
  const label = element("label", title, color);
  label.htmlFor = input.id = id;
  input.placeholder = folder ? "Workspace folder" : audio ? "Select a WAV file" : "Choose a project file";
  input.required = true;
  const browse = button("Browse…", async () => {
    $("pickTitle").textContent = title;
    $("folder").hidden = !folder;
    $("folder").onclick = () => select($("location").textContent);
    function select(path) { input.value = path; $("picker").close(); }
    async function visit(path) {
      try {
        const data = await request("browse", {path,audio});
        $("location").textContent = data.path || "";
        $("up").disabled = !data.path;
        $("folder").disabled = !data.path;
        $("up").onclick = () => visit(data.parent || "");
        $("entries").replaceChildren();
        for (const item of data.entries) {
          if (folder && !item.folder) continue;
          $("entries").append(button((item.folder ? "▸  " : "") + item.name,
            () => item.folder ? visit(item.path) : select(item.path)));
        }
        $("entries").scrollTop = 0;
      } catch (e) { await approve(e.message, true); }
    }
    $("picker").showModal();
    await visit(home);
  });
  browse.setAttribute("aria-label", "Browse " + title);
  row.append(label, input, browse);
  (typeof parent === "string" ? $(parent) : parent).append(row);
  return input;
}
$("close").onclick = () => $("picker").close();
pathField("files", "original", "Original");
pathField("files", "ours", "Yours", false, "ours");
pathField("files", "theirs", "Collaborator", false, "theirs");
pathField("workspace", "repo", "Working folder", true);
$("recent").onclick = async () => {
  const reviews = await request("reviews");
  $("snapshots").replaceChildren();
  if (!reviews.length) $("snapshots").textContent = "No saved reviews yet.";
  for (const item of reviews) {
    const resume = button(item.name + " · " + new Date(item.date).toLocaleString() + " · " + item.key.slice(0,8),
      () => loadReview("resume", {key:item.key}));
    resume.title = item.directory;
    $("snapshots").append(resume);
  }
};
$("inputs").onsubmit = e => {
  e.preventDefault();
  const probe = $("probe").checked;
  $("probe").checked = false;
  return loadReview("review", {paths:["original","ours","theirs"].map(id => $(id).value),probe});
};
async function loadReview(action, params) {
  if (dirty && !await approve("Replace this review and discard its in-memory choices?")) return;
  status("Reading project files…");
  $("analyze").disabled = true;
  try {
    session = await request(action, params);
    markReview(false);
    revision++;
    audit = session.history || [];
    $("projectName").textContent = session.paths[1];
    $("verdict").hidden = true;
    if (!session.linked) ["original","ours","theirs"].forEach((id,i) => $(id).value = session.paths[i]);
    $("destination").readOnly = !!session.linked;
    $("save").textContent = session.linked ? "Apply to working file" : "Save a copy";
    choices.clear(); historyStack.length = 0;
    for (const entry of Object.entries(session.choices)) choices.set(...entry);
    current = session.conflicts[0]; page = 0;
    $("search").value = "";
    $("unresolved").checked = false;
    $("destination").value = session.output;
    $("exportPath").value = session.output + ".decisions.json";
    $("auto").textContent = session.automatic.length + " automatic resolutions";
    $("automatic").textContent = pretty(session.automatic);
    $("warnings").textContent = session.warnings.join(" · ");
    document.querySelector("nav [data-page=review]").disabled = false;
    status("Local review · Audio verification pending");
    navigate("review"); render();
  } finally { $("analyze").disabled = false; }
}

const size = 40;
function visible() {
  const term = $("search").value.toLowerCase();
  const rows = session.conflicts.filter(c => (!$("unresolved").checked || !choices.has(c.id)) &&
    [c.field,c.kind,c.entityKey,c.track,c.trackName,c.id].join(" ").toLowerCase().includes(term));
  const key = $("sort").value;
  if (pro && key) rows.sort((a,b) => (a[key] || "").localeCompare(b[key] || ""));
  return rows;
}
function selectRow(row) {
  current = row;
  page = Math.max(0, Math.floor(visible().indexOf(row) / size));
  render();
}
function nextOpen() {
  const rows = session.conflicts;
  const start = rows.indexOf(current);
  for (let i = 1; i <= rows.length; i++) {
    const row = rows[(start + i) % rows.length];
    if (!choices.has(row.id)) {
      if (!visible().includes(row)) $("search").value = "";
      selectRow(row);
      return;
    }
  }
  render();
}
$("next").onclick = nextOpen;
$("sort").onchange = $("search").oninput = $("unresolved").onchange = () => selectRow(visible()[0]);
$("prev").onclick = () => selectRow(visible()[(page - 1) * size]);
$("more").onclick = () => selectRow(visible()[(page + 1) * size]);
function apply(entries,source = "User") {
  if (!entries.length) return;
  markReview(true);
  revision++;
  audit.push({time:new Date().toLocaleString(),source,count:entries.length,first:entries[0][0]});
  $("verdict").hidden = true;
  historyStack.push(entries.map(([id]) => [id, choices.get(id)]));
  for (const [id, value] of entries) choices.set(id, value);
  if (pro && !$("unresolved").checked) render();
  else nextOpen();
}
$("undo").onclick = () => {
  markReview(true);
  revision++;
  $("verdict").hidden = true;
  const entries = historyStack.pop();
  audit.push({time:new Date().toLocaleString(),source:"Undo",count:entries.length});
  for (const [id, value] of entries) {
    if (value === undefined) choices.delete(id);
    else choices.set(id, value);
  }
  $("search").value = ""; $("unresolved").checked = false;
  selectRow(session.conflicts.find(c => c.id === entries[0][0]));
};
function group(c) {
  if (c.kind !== "FieldValue" || !c.field || c.pluginState || choices.has(c.id)) return [];
  return visible().filter(x => x.track === c.track && x.kind === c.kind && x.field === c.field &&
    !x.pluginState && !choices.has(x.id) && x.options.map(o => o.id).join() === c.options.map(o => o.id).join());
}
function preview(rows, option) {
  const before = revision;
  const changes = new Map(rows.map(c => [c.id, option.id]));
  const summary = () => {
    $("impact").textContent = option.label + " · " + changes.size + " decisions to record, " +
      (session.conflicts.length - choices.size - changes.size) + " remaining. Prior choices stay intact.";
    $("confirm").disabled = !changes.size;
  };
  let offset = 0;
  function show() {
    $("members").replaceChildren();
    for (const c of rows.slice(offset, offset + size)) {
      const label = element("label", c.entityKey + " · " + c.field + " · Yours " +
        value(c.oursValue) + " / Collaborator " + value(c.theirsValue));
      const select = element("select");
      select.add(new Option("Leave open", ""));
      for (const o of c.options) select.add(new Option(o.label, o.id));
      select.value = changes.get(c.id) || "";
      select.onchange = () => {
        if (select.value) changes.set(c.id, select.value);
        else changes.delete(c.id);
        summary();
      };
      label.append(select); $("members").append(label);
    }
    if (offset) $("members").append(button("Previous", () => {offset -= size; show();}));
    if (offset + size < rows.length) $("members").append(button("Next", () => {offset += size; show();}));
    $("members").scrollTop = 0;
  }
  summary(); show();
  $("cancel").onclick = () => $("batch").close();
  $("confirm").onclick = async () => {
    $("confirm").disabled = true;
    try {
      await request("check");
      if (!$("batch").open) return;
      const valid = new Map(group(current).map(c => [c.id,c.options]));
      if (revision !== before || valid.size !== rows.length || rows.some(c => !valid.has(c.id)) ||
          [...changes].some(([id,value]) => !valid.get(id)?.some(o => o.id === value)))
        throw Error("Group changed. Preview again before applying.");
      apply([...changes],"Confirmed group");
    } finally { $("batch").close(); }
  };
  $("batch").showModal();
}
function value(v) {
  return v == null ? "No lifted value" : String(v.raw ?? v.value ?? v.name ?? v.target ?? v.hash ?? v.code ?? v.kind);
}
function render() {
  $("history").textContent = pretty(audit.slice(-100));
  const rows = visible(), total = session.conflicts.length, open = total - choices.size;
  if (!rows.includes(current)) current = rows[0];
  page = Math.max(0, Math.min(page, Math.ceil(rows.length / size) - 1));
  $("step").textContent = open ? "REVIEW CHANGES" : "READY TO SAVE";
  $("title").textContent = open + " open · " + choices.size + " resolved";
  $("progress").max = total || 1; $("progress").value = total ? choices.size : 1;
  $("save").disabled = !!open;
  $("verify").disabled = !!open;
  $("next").disabled = !open;
  $("undo").disabled = !historyStack.length;
  $("review").classList.toggle("pro", pro);
  $("list").hidden = pro;
  $("matrix").hidden = $("sort").hidden = !pro;
  $("list").replaceChildren();
  $("decisions").replaceChildren();
  for (const c of rows.slice(page * size, (page + 1) * size)) {
    if (pro) {
      const row = element("tr");
      row.setAttribute("aria-selected", c === current);
      const cell = element("td");
      const focus = button((c.trackName || c.track) + " · " + (c.field || c.kind), () => selectRow(c));
      focus.title = c.entityKey;
      cell.append(focus);
      row.append(cell);
      for (const v of [c.baseValue,c.oursValue,c.theirsValue]) {
        const td = element("td", value(v));
        td.title = td.textContent;
        row.append(td);
      }
      const choice = element("select");
      choice.setAttribute("aria-label", "Choice for " + c.entityKey + " " + c.field);
      choice.add(new Option("Open", ""));
      choice.options[0].disabled = true;
      for (const o of c.options) choice.add(new Option(o.label, o.id));
      choice.value = choices.get(c.id) || "";
      choice.onchange = async () => {
        if (c.kind === "AcousticVerification" &&
            !await approve("Apply this project-wide decision? " + choice.selectedOptions[0].label)) {
          choice.value = choices.get(c.id) || "";
          return;
        }
        current = c;
        const index = row.sectionRowIndex;
        apply([[c.id, choice.value]]);
        const controls = $("decisions").querySelectorAll("select");
        (controls[index] || controls[0] || $("save")).focus();
      };
      const action = element("td");
      action.append(choice);
      row.append(action);
      $("decisions").append(row);
      continue;
    }
    const b = button((choices.has(c.id) ? "✓ " : "○ ") + (c.field || c.kind), () => selectRow(c));
    b.append(element("p", c.trackName || c.entityKey));
    b.setAttribute("aria-pressed", c === current);
    $("list").append(b);
  }
  $("prev").disabled = !page;
  $("more").disabled = (page + 1) * size >= rows.length;
  $("page").textContent = rows.length ? (page * size + 1) + "–" + Math.min(rows.length, (page+1)*size) + " of " + rows.length : "No matches";
  const detail = $("detail"), c = current;
  detail.replaceChildren();
  if (!c) {
    detail.append(element("h2", open ? "No matching decisions" : "All changes accounted for"),
      element("p", open ? "Next open finds a decision outside this filter." : "Review automatic choices, then save your merged project as a new file."));
    return;
  }
  const field = c.field ? c.field[0].toUpperCase() + c.field.slice(1) : c.entityKey;
  detail.append(element("small", pro ? c.kind : "CHOOSE A VERSION", "warning"),
    element("h2", (c.trackName ? c.trackName + " · " : "") + field),
    element("p", c.explanation), element("p", "Original · " + value(c.baseValue)));
  if (c.kind === "AcousticVerification")
    detail.append(element("p","Taking a side replaces the entire project. Accept merged records a failed audio check as a warning.","warning"));
  const pair = element("div", "", "pair");
  for (const [name, side] of [["Yours","ours"],["Collaborator","theirs"]]) {
    const box = element("div", name, side);
    box.append(element("h2", value(c[side + "Value"])));
    pair.append(box);
  }
  detail.append(pair);
  const related = group(c);
  for (const option of c.options) {
    const friendly = {ours:"Keep yours",theirs:"Keep collaborator’s",base:"Use original"};
    const b = button(pro ? option.label : friendly[option.id] || option.label, async () => {
      if (c.kind !== "AcousticVerification" || await approve("Apply this project-wide decision? "+option.label)) apply([[c.id, option.id]]);
    });
    b.setAttribute("aria-pressed", choices.get(c.id) === option.id);
    detail.append(b);
  }
  if (related.length > 1) {
    detail.append(element("p", related.length + " matching edits on this track"));
    for (const o of c.options.filter(o => ["ours","theirs"].includes(o.id)))
      detail.append(button("Preview group · " + o.label, () => preview(related, o)));
  }
  const info = element("details");
  info.open = pro || !!c.pluginState;
  info.append(element("summary", "Native details and evidence"), element("pre", pretty(c)));
  detail.append(info);
}
$("checkpoint").onclick = () => checkpoint(false);
$("import").onchange = async () => {
  const file = $("import").files[0];
  if (!file) return;
  const before = revision;
  $("import").value = "";
  const entries = JSON.parse(await file.text());
  if (!Array.isArray(entries) || !entries.length) throw Error("Expected an array of decisions.");
  const valid = new Map(session.conflicts.map(c => [c.id,c.options]));
  const changes = new Map();
  for (const {conflictId,optionId} of entries) {
    if (changes.has(conflictId) || !valid.get(conflictId)?.some(o => o.id === optionId))
      throw Error("Duplicate, stale or invalid choice. No decisions imported.");
    changes.set(conflictId,optionId);
  }
  const replacements = [...changes].filter(([id,v]) => choices.has(id) && choices.get(id) !== v).length;
  await request("check");
  if (before === revision && await approve("Import "+changes.size+" decisions from "+file.name+"? This replaces "+replacements+" previous choices."))
    apply([...changes],"Import");
};
$("export").onclick = async () => {
  const data = [...choices].map(([conflictId,optionId])=>({conflictId,optionId}));
  if (!data.length) throw Error("Choose at least one resolution before exporting.");
  const path = $("exportPath").value;
  if (!await approve("Export "+data.length+" decisions to a new file?\n"+path)) return;
  await request("export", {path, data});
  status("Exported decisions to "+path);
};
$("verify").onclick = () => checkpoint(true);
async function checkpoint(verify) {
  const before = revision;
  const description = verify ? "Save review and verify this snapshot using the project folder's configuration?" : "Save this review?";
  if (!await approve(description + (session.linked ? "\nUpdate decisions for "+session.output :
    "\nA private local copy of all three inputs and your decisions will be stored. Keep the originals available for resume."))) return;
  const snapshot = await request("checkpoint", {verify,output:$("destination").value, choices:Object.fromEntries(choices)});
  if (before === revision) markReview(false);
  $("verdict").hidden = true;
  status("Review saved · " + snapshot.directory);
  if (verify) {
    const repo = session.repo || session.paths[1].replace(/[^/\\]+$/, "");
    if (before !== revision) return status("Verification completed for an earlier set of decisions. Verify again.");
    showEvidence(snapshot,repo);
  }
}
$("save").onclick = async () => {
  if (session.linked) {
    if (!await approve("Replace the working file with this resolution?\n"+session.output)) return;
    const accept = session.vcs === "p4" && await approve("Also mark this file accepted in Perforce?");
    const applied = revision;
    const result = await request("driverApply",{choices:Object.fromEntries(choices),accept});
    if (applied === revision) markReview(false);
    $("warnings").textContent = result.warnings.join(" · ");
    status("Applied "+result.path+(session.vcs === "git" ? " · Review and stage under Version control." : ""));
    return;
  }
  const output = $("destination").value;
  const before = revision;
  const preview = await request("destination",{output});
  if (revision !== before || output !== $("destination").value) return;
  const prompt = preview.replace ? "Replace the existing project? This overwrites the selected file." : "Write a new project copy?";
  if (!await approve(prompt+"\n"+preview.path+"\nSaving does not verify audio.")) {
    if (preview.replace) $("destination").value = preview.alternate;
    return;
  }
  const saved = await request("save", {output, replace:preview.replace, choices: Object.fromEntries(choices)});
  if (before === revision) markReview(false);
  status("Saved " + saved.path);
  $("warnings").textContent = saved.warnings.join(" · ");
};
document.addEventListener("keydown", e => {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "s" && !$("review").hidden) {
    e.preventDefault();
    if (!document.querySelector("dialog[open]")) $("save").click();
  }
});

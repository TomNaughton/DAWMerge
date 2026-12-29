"use strict";
const verbs = {
  diff: ["Compare projects", [], ["Left file","Right file"]],
  textconv: ["Inspect project", [], ["Project file"]],
  git: ["Git integration", ["status","install","uninstall"]],
  p4: ["Perforce integration", ["status","resolve","trigger change-content"], ["Files or changelist"]],
  resolve: ["Saved merge decisions"],
  plugin: ["Installed plug-ins", ["list"]],
  audio: ["Stems and renders", ["list-stems","add-stem","render-plan","gc"]],
  hear: ["Play or export a clip", [], ["Conflict or scope ID"]],
  report: ["Offline report"],
  verify: ["Verify audio"],
  doctor: ["Diagnostics"],
  config: ["Create configuration", ["init"]],
  state: ["Saved sessions", ["list","show","prune"], ["Session ID for Show"]]
};
function field(container, title, values, checkbox = false) {
  const label = element("label", title);
  const input = element(values ? "select" : "input");
  if (values) for (const v of values) input.add(new Option(v, v));
  if (checkbox) input.type = "checkbox";
  label.append(input);
  container.append(label);
  return input;
}
async function run(action, params, description) {
  if (!await approve("Run this action in a trusted workspace?\n\n" + description +
    "\n\nThis may modify files or configuration. Check the selection before continuing.")) return;
  $("result").hidden = false;
  $("result").textContent = "Working…";
  try {
    const result = await request(action, params);
    $("result").textContent = (result.code ? "Stopped · " + result.code : "Complete") + "\n" + result.output;
    $("result").focus();
    return result;
  } catch (e) { $("result").textContent = e.message; }
}
function tools(data) {
  home = data.home;
  $("build").textContent = data.version;
  $("guideVersion").textContent = data.version;
  $("help").onclick = () => $("guide").showModal();
  $("dismissHelp").onclick = () => $("guide").close();
  document.addEventListener("keydown", e => {
    if (e.key === "F1" && !document.querySelector("dialog[open]")) {
      e.preventDefault();
      $("guide").showModal();
    }
  });
  for (const t of data.tools) $("command").add(new Option(verbs[t.name][0], t.name));
  $("command").onchange = () => {
    const command = data.tools.find(t => t.name === $("command").value);
    const [, actions, fields = []] = verbs[command.name];
    $("summary").textContent = command.summary;
    const box = $("options");
    box.replaceChildren();
    const repo = field(box, "Project folder");
    repo.required = true;
    repo.value = $("repo").value;
    const verb = actions?.length && field(box, "Action", actions);
    const positional = fields.map(title => field(box, title));
    const all = command.name === "p4" && field(box, "Resolve all pending files", null, true);
    const options = [...command.options,
      {name:"--state-dir", takesValue:true, help:"Saved session folder"},
      {name:"--json", help:"Structured JSON output"}];
    const controls = options.map(o => {
      const title = o.help + (o.repeatable ? " (one per line)" : "");
      if (!o.repeatable) return field(box, title, null, !o.takesValue);
      const label = element("label", title), area = element("textarea");
      label.append(area); box.append(label);
      return area;
    });
    $("tool").onsubmit = e => {
      e.preventDefault();
      const args = [command.name, "--repo", repo.value];
      if (verb) args.push(...verb.value.split(" "));
      options.forEach((o, i) => {
        const input = controls[i];
        if (!o.takesValue && input.checked) args.push(o.name);
        if (o.takesValue && input.value)
          for (const value of input.value.split("\n").filter(Boolean)) args.push(o.name, value);
      });
      const paths = positional.map(p => p.value).filter(Boolean);
      if (paths.length) args.push("--", ...paths);
      const allPending = !!all && all.checked && verb.value === "resolve" && !paths.length;
      run("tool", {args, allPending}, verbs[command.name][0] +
        (allPending ? " · ALL PENDING FILES" : "") + "\n" + args.slice(1).join("\n"));
    };
  };
  $("command").onchange();
  setupWorkspace(data.operations);
  $("analyze").disabled = false;
  $("welcome").hidden = false;
  status("●  Local engine connected");
}
async function connect() {
  tools(await request("start"));
  if (typeof qualifyWindow === "function") {
    try { await qualifyWindow(); }
    catch (error) { send({action:"checkFailed",message:String(error)}); return; }
  }
  send({action:"ready"});
}
connect().catch(failed);

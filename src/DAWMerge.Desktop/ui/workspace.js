"use strict";

function setupWorkspace(operations) {
  function tab(id) {
    for (const panel of document.querySelectorAll(".work")) panel.hidden = panel.id !== id;
    for (const b of document.querySelectorAll("[data-work]"))
      b.setAttribute("aria-pressed", b.dataset.work === id);
    $("result").hidden = true;
    const password = document.querySelector("#parameters input[type=password]");
    if (password) password.value = "";
    if (id === "settings" && $("repo").value) $("readPolicy").click();
  }
  for (const b of document.querySelectorAll("[data-work]")) b.onclick = () => tab(b.dataset.work);
  $("setup").onclick = () => {navigate("version"); tab("connect");};
  $("checkClients").onclick = async () => {
    $("checkClients").disabled = true;
    $("clients").textContent = "Checking installed tools…";
    try {
      const tools = await request("clients");
      $("clients").textContent = [["Git",tools.git],["Git LFS",tools.lfs],["Perforce",tools.perforce]]
        .map(([name,ok]) => name + (ok ? " available" : " unavailable")).join(" · ");
    } catch (e) { $("clients").textContent = e.message; }
    finally { $("checkClients").disabled = false; }
  };
  const root = () => {
    if (!$("repo").value.trim()) {
      $("repo").focus();
      throw Error("Choose the workspace folder first.");
    }
    return $("repo").value;
  };
  const groups = {};
  $("refreshStates").onclick = async () => {
    const repo = root();
    const states = await request("driverStates",{repo});
    const box = $("driverStates");
    box.replaceChildren();
    if (!states.length) box.textContent = "No saved Git or Perforce merges in this folder.";
    for (const item of states) {
      const row = element("div","","row");
      const info = element("div",item.projectPath);
      info.append(element("p",item.vcs+" · "+item.status+" · "+new Date(item.createdAtUtc).toLocaleString()));
      row.append(info,button(item.applied ? "Review applied file" : "Resolve", () => {
        if (root() !== repo) throw Error("Refresh after changing workspaces.");
        return loadReview("driverReview",{repo,state:item.id});
      }));
      box.append(row);
    }
  };
  for (const name of operations) {
    const [provider, title] = name.split(" | ")[0].split(" · ");
    if (!groups[provider]) {
      const group = element("optgroup");
      group.label = provider;
      groups[provider] = group;
      $("op").append(group);
    }
    groups[provider].append(new Option(provider + " · " + title, name));
  }
  let fields = [];
  $("op").onchange = () => {
    const [action, ...params] = $("op").value.split(" | ");
    $("parameters").replaceChildren();
    $("changed").replaceChildren();
    fields = params.map(title => {
      if (title.endsWith(" form")) {
        const label = element("label", title);
        const area = element("textarea");
        area.rows = 14; area.required = true;
        label.append(area); $("parameters").append(label);
        return area;
      }
      const entry = field($("parameters"),title);
      entry.required = true;
      if (title === "Password") {entry.type="password";entry.autocomplete="current-password";}
      return entry;
    });
    $("opHelp").textContent = action.includes("LFS") ?
      "Preview rules before tracking. Large-file objects upload during a reviewed Git push. Tracking changes apply to future additions." :
      action.includes("Restore") || action.includes("Keep ") || action.includes("Abort") ?
        "This can replace working files. Save any local edits first." :
        action.includes("commit") ? "Records staged files locally. Use Share to push changes." :
          action.includes("Trust SSL server") ? "For a new SSL server, get its fingerprint independently from your administrator. Repeat the selected server address. Existing trust cannot be replaced here." :
          action.includes("Perforce") ? "Check your server and workspace under Connection before editing." : "";
  };
  $("op").onchange();
  function choose(prefix, value = "") {
    const found = operations.find(n => n.split(" | ")[0] === prefix);
    if (!found) throw Error("Unavailable action " + prefix);
    tab("actions");
    $("op").value = found;
    $("op").onchange();
    if (fields.length) fields[0].value = value;
    (fields[0] || $("op")).focus();
  }
  function shortcut(id, text, op) {
    $(id).append(button(text, () => choose(op)));
  }
  for (const [title,op] of [["Changes","Git · Changes"],["History","Git · History"],
    ["Branches","Git · Branches"],["Staged","Git · Staged changes"],["Commit","Git · Save local version (commit)"],
    ["LFS","LFS · Transfers"],["Changelists","Perforce · Changelists"],["Resolve","Perforce · Pending resolves"]])
    shortcut("shortcuts",title,op);
  for (const [title,op] of [["Open","Git · Changes"],["Create","Git · Create repository"],["Clone","Git · Clone repository"],
    ["Author name","Git · Set author name"],["Author email","Git · Set author email"],
    ["Remotes","Git · Remotes"],["Add remote","Git · Add remote"],["Check LFS","LFS · Check installation"],
    ["Install LFS","LFS · Set up repository"],["Review storage","LFS · Local storage and candidates"]])
    shortcut("gitSetup",title,op);
  for (const [title,op] of [["Choose server","Choose server"],["Connection","Connection"],["Trust SSL server","Trust SSL server"],["Sign in","Sign in"],["Workspaces","Workspaces"],
    ["Select workspace","Select workspace"],["New workspace","Workspace template"],["Streams","Streams"]])
    shortcut("p4Setup",title,"Perforce · "+op);
  function tool(verb, action) {
    navigate("tools");
    $("command").value = verb;
    $("command").onchange();
    const select = $("options").querySelector("select");
    if (select) select.value = action;
  }
  $("gitSetup").append(button("Enable DAW merges", () => tool("git","install")));
  $("p4Setup").append(button("Review resolves", () => tool("p4","resolve")));
  $("operation").onsubmit = async e => {
    e.preventDefault();
    const name = $("op").value, repo = root();
    const [value = "", other = ""] = fields.map(f => f.value);
    const password = fields[0]?.type === "password";
    if (password) fields[0].value = "";
    const response = await run("vcs", {name,repo,value,other},
      [repo,name,password ? "Password supplied privately" : value,other].filter(Boolean).join("\n"));
    if (response?.code !== 0 || name !== $("op").value || repo !== $("repo").value) return;
    const label = name.split(" | ")[0];
    const forms = {
      "Perforce · Workspace template":"Perforce · Create or update workspace",
      "Perforce · Stream template":"Perforce · Create or update stream",
      "Perforce · New changelist template":"Perforce · Create or update changelist"
    };
    if (forms[label]) choose(forms[label],response.output);
    if (label === "Git · Changes") {
      $("changed").replaceChildren();
      for (const entry of response.changes || []) {
        const row = element("div","","row");
        row.append(element("span",entry.status+"  "+entry.path));
        if (entry.conflict) {
          row.append(button("Keep yours",()=>choose("Git · Keep working branch version",entry.path)),
            button("Keep incoming",()=>choose("Git · Keep incoming version",entry.path)));
        }
        if (entry.staged) row.append(button("Unstage",()=>choose("Git · Unstage file",entry.path)));
        if (entry.modified) row.append(button("Stage",()=>choose("Git · Stage file",entry.path)));
        $("changed").append(row);
      }
    }
  };

  $("readPolicy").onclick = async () => {
    const repo = root();
    const policy = await request("policy",{repo});
    if (repo === $("repo").value) $("policy").value = policy;
    status("Saved policy · " + policy);
  };
  $("writePolicy").onclick = async () => {
    const repo = root(), update = $("policy").value;
    if (await approve("Save " + update + " to " + repo + "/.dawmerge-sharing.json?"))
      status("Saved policy · " + await request("policy",{repo,update}));
  };
  $("readSettings").onclick = async () => {
    const repo = root();
    const state = await request("configuration",{repo});
    let documentData = JSON.parse(state.previous || state.defaults);
    const defaults = JSON.parse(state.defaults);
    const box = $("configFields");
    box.replaceChildren();
    $("configSource").textContent = state.path + " · Effective plug-in mode " + state.effectiveProbe +
      (state.configFilePath && state.configFilePath !== state.path ? " · Override " + state.configFilePath : "") +
      " " + state.warnings.join(" ");
    const editors = [];
    const title = key => key.replace(/[A-Z]/g, c => " " + c.toLowerCase()).replace(/^./,c => c.toUpperCase());
    for (const [section, keys] of Object.entries(defaults)) {
      if (section === "$schema") continue;
      const group = element("details");
      group.append(element("summary",title(section)));
      if (section === "pluginProbe") group.append(element("p",
        "Probes execute code. Leave probing off unless you trust the installed plug-ins. Allowlist only specific IDs. Repository binaries are excluded."));
      for (const [key, fallback] of Object.entries(keys)) {
        const previous = documentData[section]?.[key] ?? fallback;
        let input, read;
        if (Array.isArray(fallback)) {
          const label = element("label",title(key)+(key === "allowedPlugins" ? " · one per line" : " · JSON array"));
          input = element("textarea");
          input.rows = 4;
          if (key === "allowedPlugins") {
            input.value = previous.join("\n");
            read = () => input.value.split("\n").map(s=>s.trim()).filter(Boolean);
          } else {
            input.value = pretty(previous);
            read = () => JSON.parse(input.value);
          }
          label.append(input); group.append(label);
        } else if (typeof fallback === "boolean") {
          input = field(group,title(key),null,true);
          input.checked = previous;
          read = () => input.checked;
        } else {
          input = field(group,title(key),section === "pluginProbe" && key === "mode" ? ["off","allowlist"] : null);
          input.value = previous ?? "";
          if (typeof fallback === "number") {input.type="number";input.step="any";input.required=true;}
          read = () => typeof fallback === "number" ? input.valueAsNumber : input.value || fallback;
        }
        editors.push(() => {
          const next = read();
          if (pretty(next) !== pretty(previous)) {
            documentData[section] ??= {};
            documentData[section][key] = next;
          }
        });
      }
      box.append(group);
    }
    $("editSettings").hidden = false;
    $("editSettings").onsubmit = async e => {
      e.preventDefault();
      if (root() !== repo) throw Error("The workspace changed. Reload settings.");
      documentData = JSON.parse(state.previous || state.defaults);
      for (const update of editors) update();
      if (!await approve("Save these settings?\n" + state.path + "\n" + pretty(documentData))) return;
      const saved = await request("configuration",{repo,previous:state.previous,document:documentData});
      await $("readSettings").onclick();
      status("Configuration saved · " + saved.path);
    };
  };
  $("provider").onchange = () => {
    const git = $("provider").value === "Git";
    $("branchBox").hidden = !git;
    $("branch").required = git;
    $("targetLabel").textContent = git ? "Remote" : "Pending changelist number";
    $("target").value = git ? "origin" : "";
  };
  $("cancelShare").onclick = () => $("shareReview").close();
  $("share").onsubmit = async e => {
    e.preventDefault();
    const provider = $("provider").value, repo = root();
    const destination = $("target").value, branch = $("branch").value;
    status("Checking the outgoing files…");
    const {ticket,preview} = await request("previewShare",{repo,provider,destination,branch});
    if (repo !== $("repo").value || provider !== $("provider").value ||
        destination !== $("target").value || branch !== $("branch").value || $("share").hidden || $("version").hidden)
      throw Error("The selection changed. Preview again.");
    status("Review ready");
    $("level").textContent = preview.policy + " · " + preview.items.length + " file revisions";
    $("shareTitle").textContent = preview.destination;
    $("shareItems").replaceChildren();
    for (const item of preview.items) {
      const row = element("div");
      row.append(element("b",item.file.action+" · "+item.file.path),
        element("p",item.file.version+" · "+item.verdict+" · "+item.rule,item.rule === "Allow" ? "" : "warning"),
        element("p",item.reason));
      $("shareItems").append(row);
    }
    $("shareNote").textContent = preview.blocked ?
      "Sharing is paused. Review failures and attach current evidence, then retry. Local work is preserved." :
      "DAWMerge will check these versions and the policy again before sharing.";
    $("ackBox").hidden = !preview.needsConfirmation || preview.blocked;
    $("ack").checked = false;
    $("ack").onchange = () => $("publish").disabled = preview.blocked || !$("ack").checked;
    $("publish").disabled = preview.blocked || preview.needsConfirmation;
    $("publish").textContent = provider === "Git" ? "Push branch" : "Submit changelist";
    $("publish").onclick = async () => {
      $("publish").disabled = true;
      $("shareReview").close();
      $("result").hidden = false;
      $("result").textContent = "Rechecking…";
      try {
        const result = await request("publish",{ticket,acknowledge:$("ack").checked});
        $("result").textContent = (result.code ? "Check the destination before retrying.\n" : "") + result.output;
      } catch (error) { $("result").textContent = error.message; }
      $("result").focus();
    };
    $("shareReview").showModal();
  };
}

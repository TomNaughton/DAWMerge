"use strict";
function showEvidence(snapshot, repo) {
  const data = snapshot.evidence;
  const panel = $("verdict");
  const scoped = data.scopes.filter(row => row.playable.length > 0);
  panel.hidden = false;
  panel.replaceChildren(element("small","VERIFICATION · "+snapshot.state),
    element("h2", data.verdict, data.verdict === "Verified" ? "" : "warning"),
    element("p",scoped.length+" of "+data.scopes.length+" regions have playable clips. "+
      data.scopes.filter(row=>row.trusted).length+" have trusted source audio."));
  const common = ["--repo",repo,"--state-dir",snapshot.directory,"--state",snapshot.state];
  const report = element("details");
  report.append(element("summary","Findings, coverage and file locations"),
    element("pre",[...data.findings,...data.notes,data.reportPath,snapshot.directory,pretty(data.revisions)].join("\n")));
  panel.append(report);
  if (data.reportPath) panel.append(button("Open offline report",async()=>{
    const result = await request("tool",{args:["report",...common,"--open"]});
    status(result.output,!!result.code);
  }));
  if (!data.scopes.length) return;
  const scope = field(panel,"Region",data.scopes.map((s,i) =>
    (i+1)+". "+s.trackLabel+" · "+s.startSeconds.toFixed(2)+"–"+s.endSeconds.toFixed(2)+" s"));
  const controls = element("div");
  panel.append(controls);
  scope.onchange = () => {
    const row = data.scopes[scope.selectedIndex];
    controls.replaceChildren(element("p",row.classification+" · "+(row.source || "No available source")+" · "+
      (row.trusted ? "Trusted sources" : "Missing or approximate evidence")));
    if (row.conflictId) {
      const match = session.conflicts.find(c=>c.id===row.conflictId);
      if (match) controls.append(button("Find decision",()=>{
        $("search").value=""; $("unresolved").checked=false; selectRow(match);
        $("detail").scrollIntoView({block:"center"});
      }));
    }
    if (row.playable.length >= 2) {
      const pair = element("div","","pair");
      const a = field(pair,"A",row.playable), b = field(pair,"B",row.playable);
      if (row.playable.includes("ours") && row.playable.includes("theirs")) {
        a.value="ours";b.value="theirs";
      } else b.selectedIndex=1;
      controls.append(pair,button("Compare clips",async()=>{
        if (a.value===b.value) throw Error("Choose two different versions.");
        const files=[];
        for (const side of [a.value,b.value]) {
          const name=row.scopeId+"-"+side+".wav";
          const raw=await request("clip",{name});
          const bytes=Uint8Array.from(atob(raw),c=>c.charCodeAt(0));
          files.push(new File([bytes],name,{type:"audio/wav"}));
        }
        await window.openClips(files);
      }));
    } else if (row.playable.length === 1) {
      controls.append(button("Play "+row.playable[0],async()=>{
        const result=await request("tool",{args:["hear",...common,"--side",row.playable[0],row.scopeId]});
        status(result.output,!!result.code);
      }));
    }
    if (!row.tracks.length) return;
    const attach = element("details");
    attach.append(element("summary","Attach a rendered track"));
    const track = field(attach,"Track ID",row.tracks);
    const side = field(attach,"Rendered version",Object.keys(data.revisions));
    const file = pathField(attach,"stemWav","Track render",false,"",true);
    const start = field(attach,"Start in seconds");
    start.value = "0"; start.type="number"; start.step="any"; start.min=0;
    attach.append(button("Add stem",async()=>{
      if (!file.value || !await approve("Store this render for "+track.value+" · "+side.value+"?\n"+file.value)) return;
      const result=await request("tool",{args:["audio","add-stem",...common,
        "--project",data.project,"--track",track.value,"--scope","track","--file",file.value,
        "--revision",data.revisions[side.value],"--start",start.value]});
      if (result.code) throw Error(result.output);
      panel.hidden = true;
      status("Stem attached. Run Verify audio again for the updated evidence.");
    }));
    controls.append(attach);
  };
  scope.onchange();
}

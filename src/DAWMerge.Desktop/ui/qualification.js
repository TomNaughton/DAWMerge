// Embedded only into the isolated --window-check document.
async function qualifyWindow() {
  const check = (ok, label) => { if (!ok) throw Error(label); };
  await loadReview("review", {paths:samplePaths});
  check(session.conflicts.length === 1 && $("save").disabled, "Expected a volume conflict");
  const sample = current;
  const index = sample.options.findIndex(option => option.id === "theirs");
  $("detail").querySelectorAll("button")[index].click();
  $("professional").click();
  check(choices.get(sample.id) === "theirs" && !$("save").disabled, "Mode switch lost decision");
  $("undo").click();
  const row = $("decisions").querySelector("select");
  row.value = "ours";
  row.dispatchEvent(new Event("change"));
  const output = $("destination").value;
  await request("checkpoint", {output, choices:Object.fromEntries(choices), verify:false});
  markReview(false);
  const [review] = await request("reviews");
  await loadReview("resume", {key:review.key});
  check(choices.get(sample.id) === "ours", "Resume lost decision");
  await request("save", {output, choices:Object.fromEntries(choices)});
  await loadReview("review", {paths:[samplePaths[1], output, samplePaths[1]]});
  check(!session.conflicts.length, "Saved copy did not reopen");

  // Synthetic rows exercise view scaling separately from the real engine fixture.
  $("guided").click();
  for (const count of [0,1,2,3,5,10,25,39,40,41,50,100,250,500,1000,2500,5000,10000,12500]) {
    session.conflicts = Array.from({length:count}, (_,i) => ({
      ...sample, id:String(i), track:i < 600 ? "Drums" : "Guitar", entityKey:"item "+i
    }));
    selectRow(session.conflicts.at(-1));
    check($("list").children.length <= size && $("save").disabled === !!count, "Guided count "+count);
    $("professional").click();
    check($("decisions").children.length === (count ? (count-1)%size+1 : 0), "Professional count "+count);
    $("guided").click();
    if (count !== 1000) continue;
    selectRow(session.conflicts[0]);
    const related = group(current);
    check(related.length === 600, "Unexpected group size");
    preview(related, current.options.find(o => o.id === "ours"));
    const controls = $("members").querySelectorAll("select");
    controls[0].value = "";
    controls[0].onchange();
    controls[1].value = "theirs";
    controls[1].onchange();
    await $("confirm").onclick();
    check(choices.size === 599 && !choices.has("0") && choices.get("1") === "theirs" &&
      related.slice(2).every(c => choices.get(c.id) === "ours") && $("save").disabled, "Group exceptions");
    $("undo").click();
    check(choices.size === 0, "Undo did not restore all 1000 open decisions");
  }
}

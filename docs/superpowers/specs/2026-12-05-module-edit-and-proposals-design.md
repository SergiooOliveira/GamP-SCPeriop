# Edit a student's module and propose it permanently — design

## Why

Supervisors see the same difficulty in many students and today have to add the same sub-parameters to each student
by hand, one item at a time, with small links scattered under every item. Templates are rarely perfect on the first
try, so there must be a way to turn what works for one student into a permanent change for future pathways, going up
the chain: Supervisor → Professor → Suporte, never down.

## What changes on the evaluation page

- The per-item "Adicionar sub-parâmetro" links, the descriptive-step remove buttons, and the stage-level
  "Propor parâmetro permanente" button are removed.
- Each module gets one **"Editar"** button at the bottom of the module card (for whoever can edit: see roles).
- Descriptive steps added for the student keep being shown under their item, as today (read-only on the page).

## The edit form

The builder's "Criar Novo Módulo" form, adapted to edit an existing module of **this student**:

- Same look: main items as inputs, sub-items indented with ↳, a weight box next to each graded item.
- Because a module's stages can differ, the form has **one section per stage** (Observação Passiva, Observação
  Participada, Prática Assistida, Prática Supervisionada; Componente Teórica too for the Professor) instead of one list
  applied to all four. *(My call.)*
- Module title and weight are shown; editable only by the Professor.
- Footer buttons: **Cancelar** (discard), **Propor permanentemente** (save, then create a proposal), **Guardar**
  (save for this student only).
- Feedback: buttons show "A guardar…" / "A enviar…" while working; on success the form closes and the module shows a
  green confirmation line ("Alterações guardadas" or "Guardado e proposto ao professor/ao Suporte"); errors appear in
  red inside the form and nothing is lost.

## Who can do what in the form

| | Supervisor | Professor (own pathway) | Suporte |
|---|---|---|---|
| See all items | yes, read-only, no weights | yes | yes |
| Add main items / sub-items | yes, always **descriptive** (not graded, weight 0) | yes, graded or descriptive | yes |
| Remove items | only the ones they added for this student | yes | yes |
| Rename items, change weights, module title/weight | no | yes | yes |
| Proposal goes to | the pathway's Professor | Suporte | Suporte (own queue) |

- Supervisors can only edit stages that have not ended. *(My call: matches the grading lock.)*
- Removing an item that already has grades deletes those grades and recalculates progress (same as the builder today).
- For graded items, the weights of a stage's main items must total 100%, and so must a group's sub-items; the form
  says which stage is off and does not save. *(My call; descriptive items never count.)*
- Changes saved here affect **only this student's** copy of the module.

## Proposals

- **Propor permanentemente** saves first, then creates a proposal holding a snapshot of the whole module as saved,
  plus what differs from the pathway's original module (the module this student's copy was made from): items
  added, removed, renamed, or with a new weight.
- Route, always upward: Supervisor's proposal → Professor (reject, or send on to Suporte). Professor's proposal →
  Suporte. Suporte rejects or applies. Notes are optional at each step; the proposer (and the Professor, when Suporte
  decides) is notified of the outcome.
- **Review view** (Professor and Suporte): the whole module, stage by stage; changed items in **bold** with a short
  marker (novo / alterado / removido, removed ones struck through); supervisor additions marked as descriptive.
- **Merge into the template (Suporte):** several proposals often touch the same module: the same idea worded
  differently, or different sub-parameters. Suporte resolves them on one screen per template module instead of
  accepting proposals one by one:
  - Suporte opens a template module (pre-selected by name from the proposal, since pathways do not record their
    template); every proposal waiting for that module is loaded together.
  - The template module is shown stage by stage, editable like the builder.
  - **Proposed sub-parameters float next to the parameter they belong to**, as chips showing who proposed them;
    each has **add** (✓) and **discard** (✗); Suporte can reword the text before adding.
  - **Proposed whole parameters (with their sub-parameters) sit in a side panel**, grouped by proposal; Suporte drags one
    into a stage of the module, or uses an "Adicionar a…" button (for phones and keyboards), and can reword it.
  - Proposed removals, renames and new weights (Professor proposals) show on the template item itself, with ✓ / ✗.
  - Duplicates are handled by Suporte: add one, discard the other.
  - Nothing reaches the template until Suporte presses **Guardar molde**; each stage's graded weights must total 100%
    before saving (Suporte adjusts the weight boxes; descriptive items never count).
  - Each proposed change is decided on its own. A proposal is closed when all its changes are decided: "Adicionada"
    if at least one change went in, "Recusada" otherwise. Its proposer gets one notification listing what was added
    and what was discarded (the Professor too, for a supervisor's proposal). *(My call.)*
- Existing pathways and students never change; pathways created from the template afterwards include the changes.
- The single-parameter proposal built earlier is replaced by this (not yet in production): its table is reshaped.

## Not part of this

- Supervisors rewording or removing items they did not add.
- Pushing a change to existing pathways or students.
- Recording which template a pathway came from (the pre-selection by name stays).

## Checks

- Automated tests: supervisor edits are descriptive-only and limited to their own items and open stages; Professor edits
  graded items with weight validation; the diff marks added/removed/changed correctly; routing never goes down;
  merging several proposals into one template module adds, discards and updates each change independently, closes a
  proposal only when all its changes are decided, and keeps each stage at 100%; existing pathways unchanged; a pathway
  created from the template afterwards has the changes.
- Browser walk-through as Supervisor, Professor and Suporte, at desktop and phone width, light and dark.

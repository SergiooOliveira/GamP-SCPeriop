# Module Edit and Proposals Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** One "Editar" form per module on the evaluation page (supervisor adds descriptive items, Professor/Suporte edit anything), "Propor permanentemente" sends the edited module up the chain, and Suporte merges all waiting proposals for a template module on one screen.

**Architecture:** The edited module travels as a plain tree DTO (`ModuleTreeDto`: stages → items → sub-items). The server owns every rule: `ModuleEditService` applies a tree to a student's module copy with role rules; `ModuleDiff` compares the copy with the pathway's original module and produces a snapshot tree with change markers; `ModuleProposalService` routes proposals up (Supervisor → Professor → Suporte); `TemplateMergeService` applies Suporte's final template tree plus per-change decisions. One Blazor `ModuleEditor` component edits a tree and is reused by the evaluation-page modal and the merge page. The single-parameter proposal and the per-item sub-parameter endpoints are removed.

**Tech Stack:** ASP.NET Core 10, EF Core 10 (SQL Server), Blazor WebAssembly, xUnit + EF InMemory, System.Text.Json for the snapshot column.

**Spec:** `docs/superpowers/specs/2026-12-05-module-edit-and-proposals-design.md`

## Global Constraints

- Route only upward: Supervisor → Professor → Suporte; Professor → Suporte; Suporte proposals go to Suporte's own queue. No step sends anything down.
- Supervisor edits: only add items/sub-items, always descriptive (Weight 0); remove only items they created (`CreatedById == me`); never rename, re-weight or remove others' items; never in a stage that has ended (`EvaluationWindow.HasEnded`). Componente Teórica is not shown to supervisors.
- Professor (own pathway) and Suporte: add, remove, rename, re-weight anything in the student's copy; graded main items of each stage must total 100% (±0.01) and graded sub-items of each group must total 100%; descriptive items never count. Weights rounded to 2 decimals.
- Removing an item that has grades deletes those grades and recalculates the enrollment's progress.
- Saving affects only that student's copy. Existing pathways/students never change when a template changes.
- UI text Portuguese (pt-PT); code English; no `Co-Authored-By` in commits.
- Visual feedback: buttons show "A guardar…" / "A enviar…"; on success the modal closes and a green line under the module says "Alterações guardadas" or "Guardado e proposto ao professor" / "…ao Suporte"; errors in red inside the form, nothing lost.

## Review Focus

- Two supervisors propose the same idea worded differently for the same module: both appear as separate chips/cards on the merge page and each can be decided independently → test in Task 5.
- A proposal whose student copy was edited several times: the snapshot shows all differences from the pathway's module, not just the last save → test in Task 3.
- Template already changed since the pathway was created (an earlier merge): merging keeps the template's extra items and the save is refused until each stage totals 100% → test in Task 5.
- Supervisor tampers with the request (sends a weight > 0, renames a Professor item, deletes a template item, edits an ended stage) → server refuses with a Portuguese message → test in Task 2.
- A copy made before `OriginalComponentId` existed (current data, live server) still diffs correctly by stage + parent title + title → test in Task 3.

---

## File Structure

| File | Responsibility |
|---|---|
| `Gamp-SCPeriop.Shared/Entity/Model/ModuleTreeDto.cs` | `ModuleTreeDto`, `StageTreeDto`, `ItemTreeDto` (edit + snapshot tree, with change markers) |
| `Gamp-SCPeriop.Shared/Data/ModuleProposal.cs` | Proposal entity (snapshot JSON, status, route) |
| `Gamp-SCPeriop.Shared/Entity/Model/ModuleProposalDtos.cs` | List/detail/decision DTOs, merge request DTO |
| `Gamp-SCPeriop.Shared/Data/ModuleComponent.cs` | + `CreatedById`, `OriginalComponentId` |
| `GamP-SCPeriop.Server/Services/ModuleEditService.cs` | Load a copy as a tree; apply an edited tree with role rules |
| `GamP-SCPeriop.Server/Services/ModuleDiff.cs` | Pure: base components + copy components → snapshot tree with markers |
| `GamP-SCPeriop.Server/Services/ModuleProposalService.cs` | Create / forward / reject / list proposals, notifications |
| `GamP-SCPeriop.Server/Services/TemplateMergeService.cs` | Load template module tree + waiting proposals; save merged tree + decisions; close proposals |
| `GamP-SCPeriop.Server/Controllers/ModuleEditController.cs` | Edit + propose endpoints |
| `GamP-SCPeriop.Server/Controllers/ModuleProposalController.cs` | Review, forward, reject, merge endpoints |
| `GamP-SCPeriop/Components/ModuleEditor.razor` | Edits a `ModuleTreeDto` (role flags, slots for merge chips) |
| `GamP-SCPeriop/Components/ModuleSnapshotView.razor` | Read-only whole module with changes in bold |
| `GamP-SCPeriop/Pages/TemplateMerge.razor` | `/templates/merge` page for Suporte |
| removed | `ParameterProposal*`, `SubParameterService*`, `ParameterProposalsPanel`, sub-parameter endpoints |

---

### Task 1: Data model and migration

**Files:** Modify `ModuleComponent.cs`, `AppDbContext.cs`, `PathwayService.cs` (EnrollStudentAsync), `DbSeeder.cs` (clear table); create `ModuleTreeDto.cs`, `ModuleProposal.cs`, `ModuleProposalDtos.cs`; delete `ParameterProposal.cs`, `ParameterProposalDtos.cs`, `ParameterProposalStatus.cs`, `ParameterProposalService.cs`, `ParameterProposalController.cs`, `ParameterProposalsPanel.razor`, `ParameterProposalServiceTests.cs` (and their uses in `Program.cs`, `Dashboard.razor`, `ExtensionRequests.razor`, `StudentEvaluation.razor`); migration `ModuleProposals`. Test: `GamP-SCPeriop.Tests/EnrollmentCopyTests.cs`.

**Interfaces — Produces:**
- `ModuleComponent.CreatedById : int?`, `ModuleComponent.OriginalComponentId : int?` (the pathway component a copy was cloned from).
- `enum ItemChange { None, Added, Removed, Renamed, WeightChanged }`; `enum ChangeDecision { Pending, Accepted, Discarded }`.
- `ItemTreeDto { int? Id; string Title; float Weight; bool IsDescriptive => Weight == 0; bool Locked; bool CanRemove; ItemChange Change; string? OldTitle; float? OldWeight; string? Key; ChangeDecision Decision; List<ItemTreeDto> Children }`
- `StageTreeDto { ModuleStage Stage; bool Locked; List<ItemTreeDto> Items }`; `ModuleTreeDto { int ModuleId; string Title; float Weight; List<StageTreeDto> Stages }`
- `enum ProposalStatus { WithTeacher = 0, WithSupport = 1, Closed = 2, Rejected = 3 }`
- `ModuleProposal { Id; EnrollmentId; Enrollment?; ModuleId; ModuleTitle (200); ProposedById; UserRole ProposerRole; ProposalStatus Status; string SnapshotJson; TeacherNote? (500); DecisionNote? (500); DecidedById?; DecidedAt?; CreatedAt }` — FK Enrollment cascade, users restrict.

- [ ] Step 1: Failing test `Enroll_copies_remember_their_original_component` (EnrollStudentAsync → every copied component's `OriginalComponentId` = the pathway component it came from; parent/child structure intact).
- [ ] Step 2: Run → fails (property missing).
- [ ] Step 3: Implement the entities/DTOs, set `OriginalComponentId` in `EnrollStudentAsync`, delete the single-parameter feature, `dotnet ef migrations add ModuleProposals` (drops `ParameterProposals`, adds `ModuleProposals` + 2 nullable columns).
- [ ] Step 4: `dotnet test` → all pass (the deleted tests are gone; build clean).
- [ ] Step 5: Commit "Module proposals data model; copies remember their original component".

### Task 2: ModuleEditService (student copy)

**Files:** create `ModuleEditService.cs`; delete `SubParameterService.cs`, `SubParameterServiceTests.cs` and the two sub-parameter endpoints in `EvaluationController.cs`. Test: `ModuleEditServiceTests.cs`.

**Interfaces — Produces:**
- `record Editor(int UserId, UserRole Role)` (Role is Support/Teacher/Supervisor as resolved by the controller).
- `Task<ModuleTreeDto?> LoadAsync(int enrollmentId, int moduleId, Editor editor, DateTime today)` — copy as tree; sets `Locked`/`CanRemove` per the role rules; omits Teórica for supervisors; null if the module is not in the enrollment.
- `Task<string?> SaveAsync(int enrollmentId, int moduleId, ModuleTreeDto edited, Editor editor, DateTime today)` — returns a Portuguese error or null. Matches items by `Id`; `Id == null` = new; existing ids absent from the tree = removed. New items get `CreatedById = editor.UserId`, `IsFromTemplate = false`. Deletes evaluations of removed items and calls `EvaluationRules.RecalculateEnrollmentProgressAsync`.

Errors (exact text): `"Os supervisores só podem acrescentar itens descritivos."`, `"Só pode remover os itens que acrescentou."`, `"Só o professor pode alterar ou remover este item."`, `"A fase \"{stage}\" já terminou: não pode ser alterada."`, `"Os pesos de \"{stage}\" têm de somar 100% (estão em {sum}%)."`, `"Os sub-parâmetros de \"{title}\" têm de somar 100% (estão em {sum}%)."`, `"Escreva um nome para todos os itens."`

- [ ] Step 1: Failing tests:
  - `Supervisor_adds_descriptive_items_and_sub_items` (new main item + new sub-item saved with Weight 0, CreatedById = supervisor)
  - `Supervisor_cannot_add_graded_or_touch_others_items` (weight > 0 → first error; rename/delete Professor item → third error; nothing saved)
  - `Supervisor_removes_only_own_items`
  - `Supervisor_cannot_edit_an_ended_stage`
  - `Teacher_edits_graded_items_and_weights_must_total_100` (new graded item 20% with others 40/40 → saved; 90% total → weight error naming the stage)
  - `Removing_a_graded_item_deletes_its_grades_and_recalculates_progress`
  - `Load_marks_locked_and_removable_items_per_role` (supervisor: template items Locked, own items CanRemove, Teórica absent)
- [ ] Step 2: Run → fail. Step 3: implement. Step 4: run → pass. Step 5: commit "Edit a student's module copy with role rules".

### Task 3: ModuleDiff

**Files:** create `ModuleDiff.cs`. Test: `ModuleDiffTests.cs`.

**Interfaces — Produces:** `static ModuleTreeDto ModuleDiff.Snapshot(Module copy, IReadOnlyList<ModuleComponent> copyComponents, IReadOnlyList<ModuleComponent> baseComponents)` — the copy's tree (all stages, Teórica included) with markers: Added (no base match), Renamed (title differs), WeightChanged (weight differs), plus base items missing from the copy inserted with `Removed` at their base position; every changed node gets a new `Key` (GUID string) and `Decision = Pending`. Matching: `OriginalComponentId` when set, else same stage + same parent title + same title (case-insensitive, trimmed).

- [ ] Step 1: Failing tests: `Unchanged_copy_has_no_markers`, `Added_removed_renamed_and_reweighted_are_marked`, `Added_group_keeps_its_children_under_one_change`, `Old_copies_without_original_ids_match_by_title` (Review Focus), `All_differences_since_the_pathway_are_shown_after_several_saves` (Review Focus).
- [ ] Step 2–5: fail → implement → pass → commit "Diff a student's module against the pathway's original".

### Task 4: ModuleProposalService

**Files:** create `ModuleProposalService.cs`. Test: `ModuleProposalServiceTests.cs`.

**Interfaces — Consumes:** `ModuleDiff.Snapshot`. **Produces:**
- `Task<(int? Id, string? Error)> ProposeAsync(int enrollmentId, int moduleId, Editor editor)` — snapshot vs the copy's `OriginalModuleId` module; error `"Não há alterações para propor."` when nothing changed; Supervisor → `WithTeacher` (notify pathway's Professor), Professor/Suporte → `WithSupport` (notify every Suporte user). Notifications point to `/extension-requests`.
- `Task<string?> ForwardAsync(int id, string? note, int teacherId)` — only `WithTeacher` → `WithSupport`.
- `Task<string?> RejectAsync(int id, string? note, int userId)` — `WithTeacher` or `WithSupport` → `Rejected`; notify proposer (and Professor if it was with Suporte).
- `Task<List<ModuleProposalDto>> ListAsync(IQueryable<ModuleProposal>)`; `Task<ModuleProposalDetailDto?> GetAsync(int id)` (includes `ModuleTreeDto Snapshot`).

- [ ] Step 1: Failing tests: `Supervisor_proposal_goes_to_the_teacher`, `Teacher_proposal_goes_straight_to_support`, `Forward_only_from_teacher_to_support` (forwarding twice / from Suporte fails), `Reject_notifies_the_proposer`, `Nothing_changed_cannot_be_proposed`.
- [ ] Step 2–5: fail → implement → pass → commit "Route module proposals upward".

### Task 5: TemplateMergeService

**Files:** create `TemplateMergeService.cs`. Test: `TemplateMergeServiceTests.cs`.

**Interfaces — Produces:**
- `Task<TemplateMergeDto?> LoadAsync(int moduleTemplateId)` — `{ ModuleTreeDto Template; List<ModuleProposalDetailDto> Proposals }`: the template module as a tree (ids = ComponentTemplate ids) and every `WithSupport` proposal whose `ModuleTitle` equals the template module's title (case-insensitive).
- `Task<string?> SaveAsync(int moduleTemplateId, TemplateMergeRequestDto request, int supportId)` — `request = { ModuleTreeDto Template; List<DecisionDto> Decisions }`, `DecisionDto { int ProposalId; string Key; bool Accepted }`. Applies the tree to the template module (update by id, add new, delete missing), same 100% weight rules and messages as Task 2; records decisions into each proposal's snapshot; a proposal whose changed nodes are all decided → `Closed` (if any accepted, title "Proposta adicionada ao molde") or `Rejected` ("Proposta recusada"), proposer notified with lists "Adicionado: …" / "Descartado: …" (and the Professor for supervisor proposals).
- `List<TemplateModuleOptionDto>` lister for the picker (template · module), pre-selection by module title.

- [ ] Step 1: Failing tests: `Two_proposals_for_the_same_module_are_loaded_together`, `Each_change_is_decided_independently` (Review Focus: duplicate wording — accept one, discard the other; both proposals close with the right notification lines), `Proposal_stays_open_until_all_its_changes_are_decided`, `Template_extra_items_are_kept_and_save_refused_until_100` (Review Focus), `Existing_pathways_unchanged_and_new_pathway_gets_the_merge` (PathwayService.CreatePathwayAsync after merge).
- [ ] Step 2–5: fail → implement → pass → commit "Merge waiting proposals into a template module".

### Task 6: API

**Files:** create `ModuleEditController.cs`, `ModuleProposalController.cs`; register services in `Program.cs`.

Routes and checks:
- `GET api/ModuleEdit/enrollment/{enrollmentId}/module/{moduleId}` — Staff; editor role: Supervisor needs `CanGradeEnrollmentAsync`, Teacher/Support need `CanManageEnrollmentAsync`.
- `PUT api/ModuleEdit/enrollment/{enrollmentId}/module/{moduleId}` (body `ModuleTreeDto`) — same checks → `SaveAsync`.
- `POST api/ModuleEdit/enrollment/{enrollmentId}/module/{moduleId}/propose` (body `ModuleTreeDto`) — save, then `ProposeAsync`; returns `{ sentTo: "professor" | "suporte" }`.
- `GET api/ModuleProposal/with-teacher` (TeacherOrSupport; Teacher: own pathways), `GET api/ModuleProposal/with-support` (Support), `GET api/ModuleProposal/{id}` (Teacher of the pathway or Support), `PUT {id}/forward` (CanManageEnrollment), `PUT {id}/reject` (WithTeacher: CanManageEnrollment; WithSupport: Support only).
- `GET api/ModuleProposal/template-modules`, `GET api/ModuleProposal/merge/{moduleTemplateId}`, `PUT api/ModuleProposal/merge/{moduleTemplateId}` — Support only.

- [ ] Step 1: Build; extend the scratch permission matrix (Task 10) with these routes. Step 2: commit "Module edit and proposal endpoints".

### Task 7: Editor on the evaluation page

**Files:** create `Components/ModuleEditor.razor`; modify `Pages/StudentEvaluation.razor` (remove per-item add links, stage-level proposal button and DescriptiveSteps remove buttons; add one "Editar" button at the bottom of each module card for Supervisor (CanGrade) / Professor (CanEdit) / Suporte; modal with `ModuleEditor` + footer Cancelar / Propor permanentemente / Guardar; green feedback line under the module).

`ModuleEditor` parameters: `ModuleTreeDto Tree`, `bool CanGrade` (weight boxes + "avaliado/descritivo" toggle for new items), `bool CanEditModuleHeader`, `RenderFragment<ItemTreeDto>? ItemExtras` (merge chips), `RenderFragment<StageTreeDto>? StageExtras` (drop zone). Look of "Criar Novo Módulo": main items as inputs, ↳ sub-items, dashed "+ sub-parâmetro…" / "+ novo parâmetro nesta fase…", Locked items grey read-only, ✕ only where `CanRemove`, "Descritivo" tag on weight-0 items, per-stage total "Pesos avaliados: N%" (green at 100, red otherwise).

- [ ] Step 1: Build. Step 2: browser check as Supervisor (add main + sub, save, propose → feedback line, Professor notified), Professor (graded item, weights error shown in red, save), phone width + dark mode. Step 3: commit "Edit a student's module from the evaluation page".

### Task 8: Review on the requests page

**Files:** create `Components/ModuleSnapshotView.razor` (whole module stage by stage; changed items bold with "novo / alterado / removido" markers, removed struck through, "Descritivo" tags); modify `Pages/ExtensionRequests.razor` (section "Propostas de módulos": Professor sees `with-teacher` → Ver / Enviar ao Suporte / Recusar + note; Suporte also sees `with-support` grouped by module title → "Juntar no molde" opens `/templates/merge?module={title}`), `Pages/Dashboard.razor` banner count.

- [ ] Step 1: Build. Step 2: browser check as Professor and Suporte. Step 3: commit "Review module proposals".

### Task 9: Merge page

**Files:** create `Pages/TemplateMerge.razor` (`/templates/merge`, Support only).

- Template module picker (pre-selected by `?module=` title), `ModuleEditor` with the template tree (CanGrade).
- `ItemExtras`: proposed sub-items for that item (matched by parent title) as chips "＋ texto · proponente" with ✓ (adds the child to the tree, editable) / ✕; Professor renames/weights/removals shown on the item with ✓ / ✕.
- Side panel "Parâmetros propostos": each proposed new main item (with children) as a draggable card (HTML5 `draggable`, `@ondragstart`, stage `@ondrop` via `StageExtras` drop zone) plus "Adicionar a… ▾" stage select; ✕ discards; text editable before adding.
- Footer Cancelar / Guardar molde → `PUT merge`; feedback; refused saves show the weight message.

- [ ] Step 1: Build. Step 2: browser check with two overlapping supervisor proposals and one Professor proposal: accept one duplicate, discard the other, drag a parameter in, fix weights, save; then create a pathway from the template and see the new items. Step 3: commit "Merge proposals into the template".

### Task 10: Test data and full check

**Files:** `DbSeeder.cs` (replace the old sample proposals: two supervisor proposals on the same module with overlapping wording forwarded to Suporte, one waiting for the Professor, one Professor proposal with a weight change), scratch matrix script.

- [ ] Step 1: Reseed; run `dotnet test` (all pass) and the permission matrix including Task 6 routes (supervisor of another student 403, other Professor 403, student 403, non-Support merge 403).
- [ ] Step 2: Browser walk-through at desktop and phone width, light and dark.
- [ ] Step 3: Commit "Test data for module proposals".

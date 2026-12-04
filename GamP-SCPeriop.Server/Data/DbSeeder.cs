using GamP_SCPeriop.Helpers;
using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Data.Template;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text;

namespace GamP_SCPeriop.Server.Data
{
    /// <summary>
    /// Development-only test data. Wipes users, templates, pathways, enrollments, evaluations, badges,
    /// extension requests and notifications, then recreates a realistic data set the same way the app does it:
    ///   1. the Pathway Templates ("Moldes"), with their modules, parameters and badge templates;
    ///   2. each Teacher's pathway created FROM a template (same code as the "create pathway" button);
    ///   3. the Teacher setting the stage dates, enrolling students and choosing each one's supervisor
    ///      (two students are left without one, so their pathway cannot start);
    ///   4. grades by the supervisors, badges and notifications according to how far each stage is;
    ///   5. extension requests (pending, approved with another date, rejected) and missing-supervisor warnings.
    /// Run it with: dotnet run --project GamP-SCPeriop.Server -- --seed
    /// </summary>
    public class DbSeeder
    {
        public const string TestPassword = "Teste123!";
        public const string TestEmailDomain = "gamp.test";

        // Length of each module in days, and how those days are split between the timeline stages
        private const int ModuleLengthDays = 21;
        private static readonly int[] StageLengthDays = { 4, 5, 6, 6 };

        private readonly AppDbContext _context;
        private readonly PathwayService _pathways;
        private readonly ILogger<DbSeeder> _logger;

        private Random _random = new();
        private DateTime _today;

        public DbSeeder(AppDbContext context, PathwayService pathways, ILogger<DbSeeder> logger)
        {
            _context = context;
            _pathways = pathways;
            _logger = logger;
        }

        public async Task<SeedSummary> ResetAndSeedAsync()
        {
            SeedSummary summary = null!;

            // EnableRetryOnFailure requires user transactions to run inside the execution strategy
            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                _random = new Random(2026); // Same data on every run
                _today = DateTime.Today;

                await using var transaction = await _context.Database.BeginTransactionAsync();
                await ClearDataAsync();
                summary = await SeedAsync();
                await transaction.CommitAsync();
            });

            _context.ChangeTracker.Clear();
            _logger.LogInformation("Test data seeded: {Summary}", summary);
            return summary;
        }

        #region Clear

        private async Task ClearDataAsync()
        {
            // Order matters: children before parents (several relations are DeleteBehavior.Restrict)
            await _context.UserBadges.ExecuteDeleteAsync();
            await _context.DeadlineExtensionRequests.ExecuteDeleteAsync();
            await _context.ModuleProposals.ExecuteDeleteAsync();
            await _context.Notifications.ExecuteDeleteAsync();
            await _context.ComponentEvaluations.ExecuteDeleteAsync();
            await _context.EnrollmentModules.ExecuteDeleteAsync();
            await _context.Enrollments.ExecuteDeleteAsync();
            await _context.Badges.ExecuteDeleteAsync();
            await _context.ModuleStageTimelines.ExecuteDeleteAsync();
            await _context.ModuleComponents.Where(c => c.ParentComponentId != null).ExecuteDeleteAsync();
            await _context.ModuleComponents.ExecuteDeleteAsync();
            await _context.Modules.ExecuteDeleteAsync();
            await _context.Pathways.ExecuteDeleteAsync();

            // Templates are recreated too (the original sample "Moldes" included)
            await _context.BadgeTemplates.ExecuteDeleteAsync();
            await _context.ComponentTemplates.Where(c => c.ParentComponentTemplateId != null).ExecuteDeleteAsync();
            await _context.ComponentTemplates.ExecuteDeleteAsync();
            await _context.ModuleTemplates.ExecuteDeleteAsync();
            await _context.PathwayTemplates.ExecuteDeleteAsync();

            await _context.Users.ExecuteDeleteAsync();
        }

        #endregion

        #region Seed

        private async Task<SeedSummary> SeedAsync()
        {
            // BCrypt is slow on purpose, so every test account shares one hash
            var passwordHash = BCrypt.Net.BCrypt.HashPassword(TestPassword);

            var support = SupportNames.Select(n => NewUser(n, UserRole.Support, passwordHash)).ToList();
            var teachers = TeacherNames.Select(n => NewUser(n, UserRole.Teacher, passwordHash)).ToList();
            var supervisors = SupervisorNames.Select(n => NewUser(n, UserRole.Supervisor, passwordHash)).ToList();
            var students = StudentNames.Select(n => NewUser(n, UserRole.Student, passwordHash)).ToList();

            _context.Users.AddRange(support);
            _context.Users.AddRange(teachers);
            _context.Users.AddRange(supervisors);
            _context.Users.AddRange(students);
            await _context.SaveChangesAsync();

            // 1. The templates
            var templateIds = new List<int>();
            foreach (var templatePlan in TemplatePlans)
                templateIds.Add(await CreateTemplateAsync(templatePlan));

            int enrollmentCount = 0, evaluationCount = 0, badgeCount = 0, userBadgeCount = 0;
            int unassignedCount = 0;
            var extensionCandidates = new List<ExtensionCandidate>();

            foreach (var plan in PathwayPlans)
            {
                var teacher = teachers[plan.TeacherIndex];
                var templatePlan = TemplatePlans[plan.TemplateIndex];
                var pathwayStart = _today.AddDays(plan.StartOffsetDays);

                // 2. The Teacher creates the pathway from a template (modules, parameters and badges are copied)
                var pathway = await _pathways.CreatePathwayAsync(new PathwayCreateDto
                {
                    Title = plan.Title,
                    ProfessorId = teacher.Id,
                    TemplateId = templateIds[plan.TemplateIndex],
                    MinimumPassScore = 50,
                    MinimumApprovalScore = 80,
                    StartDate = pathwayStart,
                    EndDate = pathwayStart.AddDays(templatePlan.ModuleIndexes.Length * ModuleLengthDays - 1)
                });
                pathway.IsArchived = plan.IsArchived;

                // 3. ...and sets the stage dates in the builder, module after module
                var baseModules = await _context.Modules
                    .Include(m => m.StageTimelines)
                    .Where(m => m.PathwayId == pathway.Id)
                    .OrderBy(m => m.OrderIndex)
                    .ToListAsync();
                for (int order = 0; order < baseModules.Count; order++)
                    SetStageDates(baseModules[order], pathwayStart.AddDays(order * ModuleLengthDays));
                await _context.SaveChangesAsync();

                // Badges copied from the template: module badges point at the pathway's (base) modules
                var badges = await _context.Badges.Where(b => b.PathwayId == pathway.Id).ToListAsync();
                badgeCount += badges.Count;
                var moduleBadges = badges
                    .Where(b => b.TriggerType == BadgeTriggerType.ModuleCompletion && int.TryParse(b.TriggerValue, out _))
                    .ToDictionary(b => int.Parse(b.TriggerValue));
                var excellenceBadge = badges.FirstOrDefault(b => b.TriggerType == BadgeTriggerType.ExcellenceGrade);
                var pathwayBadge = badges.FirstOrDefault(b => b.TriggerType == BadgeTriggerType.PathwayMilestone);

                // 4. Students enrolled (each gets independent copies of the modules)
                for (int position = 0; position < plan.StudentIndexes.Length; position++)
                {
                    var studentIndex = plan.StudentIndexes[position];
                    var student = students[studentIndex];
                    // Supervisors are per student: in each pathway they alternate between two supervisors
                    User? supervisor = plan.UnassignedStudentIndexes.Contains(studentIndex)
                        ? null
                        : supervisors[(plan.SupervisorIndex + position % 2) % supervisors.Count];
                    var skill = SkillProfiles[studentIndex % SkillProfiles.Length];

                    var enrollment = await _pathways.EnrollStudentAsync(student.Id, pathway.Id);
                    enrollmentCount++;
                    if (supervisor != null)
                    {
                        enrollment.SupervisorId = supervisor.Id;
                        _context.Notifications.Add(NewNotification(supervisor, teacher, pathwayStart.AddDays(-7),
                            "Novo estudante atribuído",
                            $"{student.FullName} no percurso \"{pathway.Title}\" foi-lhe atribuído para avaliação.",
                            $"/evaluate/{enrollment.Id}"));
                    }
                    else
                    {
                        unassignedCount++;
                    }

                    var clones = await _context.Modules
                        .Include(m => m.Components)
                        .Include(m => m.StageTimelines)
                        .Where(m => _context.EnrollmentModules.Any(em => em.EnrollmentId == enrollment.Id && em.ModuleId == m.Id))
                        .ToListAsync();

                    // 5. Evaluations, depending on how far along each stage is
                    var evaluations = new List<ComponentEvaluation>();
                    foreach (var clone in clones.Where(_ => supervisor != null))
                    {
                        foreach (var component in clone.Components.Where(c => EvaluationRules.IsGradable(c, clone.Components)))
                        {
                            var evaluation = Evaluate(component, clone, enrollment, skill, plan.IsArchived);
                            if (evaluation != null) evaluations.Add(evaluation);
                        }
                    }
                    _context.ComponentEvaluations.AddRange(evaluations);
                    if (supervisor != null && !plan.IsArchived)
                    {
                        extensionCandidates.AddRange(clones
                            .SelectMany(c => c.StageTimelines!.Select(t => new { Clone = c, Timeline = t }))
                            .Where(x => x.Timeline.StartDate <= _today && x.Timeline.EndDate >= _today) // requests only for the stage in progress
                            .Select(x => new ExtensionCandidate(enrollment.Id, x.Clone.Id, x.Timeline.Stage, supervisor.Id, teacher.Id)));
                    }
                    evaluationCount += evaluations.Count;

                    enrollment.ProgressPercentage = EvaluationRules.CalculateProgress(clones.SelectMany(c => c.Components).ToList(), evaluations);
                    enrollment.IsStarred = !plan.IsArchived && _random.Next(4) == 0;

                    // 6. Badges earned (same thresholds as BadgeService) + their notifications
                    var earned = new List<(Badge Badge, DateTime At)>();
                    foreach (var clone in clones)
                    {
                        var moduleEvaluations = evaluations.Where(e => clone.Components.Any(c => c.Id == e.ModuleComponentId)).ToList();
                        if (moduleEvaluations.Any()
                            && EvaluationRules.CalculateProgress(clone.Components, moduleEvaluations) >= 65
                            && moduleBadges.TryGetValue(clone.OriginalModuleId!.Value, out var moduleBadge))
                        {
                            earned.Add((moduleBadge, moduleEvaluations.Max(e => e.EvaluatedAt)));
                        }
                    }

                    var consistent = evaluations.Where(e => e.Status == ComponentStatus.Consistente).OrderBy(e => e.EvaluatedAt).ToList();
                    if (excellenceBadge != null && consistent.Count >= 5)
                        earned.Add((excellenceBadge, consistent[4].EvaluatedAt));

                    if (pathwayBadge != null && enrollment.ProgressPercentage >= 100)
                        earned.Add((pathwayBadge, evaluations.Max(e => e.EvaluatedAt)));

                    foreach (var (badge, at) in earned)
                    {
                        _context.UserBadges.Add(new UserBadge { UserId = student.Id, BadgeId = badge.Id, EarnedAt = at });
                        _context.Notifications.Add(NewNotification(student, supervisor ?? teacher, at,
                            "Nova Conquista! 🏆",
                            $"Desbloqueaste a badge '{badge.Name}'!",
                            "/badges"));
                    }
                    userBadgeCount += earned.Count;

                    if (evaluations.Any())
                    {
                        _context.Notifications.Add(NewNotification(student, supervisor!, evaluations.Max(e => e.EvaluatedAt),
                            "Atualização de Avaliação 📊",
                            $"O supervisor atualizou as tuas avaliações no percurso '{pathway.Title}'.",
                            $"/pathway/{pathway.Id}"));
                    }

                    await _context.SaveChangesAsync();
                }
            }

            // 7. Extension requests, through the same service as the app: one pending, one approved with another date, one rejected
            var extensionCount = await SeedExtensionRequestsAsync(extensionCandidates);

            // 8. Module proposals for the review and merge screens
            var proposalCount = await SeedModuleProposalsAsync();

            // 9. Warnings to the Teachers about students without a supervisor (same job the server runs daily)
            await SupervisorReminderJob.RunAsync(_context, _today);

            return new SeedSummary
            {
                Support = support.Count,
                Teachers = teachers.Count,
                Supervisors = supervisors.Count,
                Students = students.Count,
                Templates = TemplatePlans.Length,
                Pathways = PathwayPlans.Length,
                Enrollments = enrollmentCount,
                WithoutSupervisor = unassignedCount,
                ExtensionRequests = extensionCount,
                ModuleProposals = proposalCount,
                Evaluations = evaluationCount,
                Badges = badgeCount,
                BadgesEarned = userBadgeCount,
                Password = TestPassword
            };
        }

        /// <summary>
        /// A Pathway Template as the admin builds it in "Pathway Templates": modules with weights, theory items,
        /// the same parameters in all 4 practical stages, and the template's badges.
        /// </summary>
        private async Task<int> CreateTemplateAsync(TemplatePlan plan)
        {
            var template = new PathwayTemplate
            {
                Title = plan.Title,
                Description = plan.Description,
                MinimumApprovalScore = 80,
                IsAdminBase = true
            };

            var moduleWeights = SplitWeights(plan.ModuleIndexes.Length);
            var practicalStages = ModuleStageHelper.GetTimelineStages().ToList();

            for (int order = 0; order < plan.ModuleIndexes.Length; order++)
            {
                var blueprint = ModuleCatalog[plan.ModuleIndexes[order]];
                var moduleTemplate = new ModuleTemplate { Title = blueprint.Title, Weight = moduleWeights[order], OrderIndex = order };

                // Theory items: no weight (theory is never graded)
                for (int i = 0; i < blueprint.Theory.Length; i++)
                {
                    moduleTemplate.ComponentTemplates.Add(new ComponentTemplate
                    {
                        Title = blueprint.Theory[i].Title,
                        Description = blueprint.Theory[i].Description,
                        Stage = ModuleStage.Teorica,
                        Weight = 0,
                        OrderIndex = i
                    });
                }

                // Like the "new module" form: the same parameters in every practical stage, weights adding up to 100
                var parameterWeights = SplitWeights(blueprint.Parameters.Length);
                foreach (var stage in practicalStages)
                {
                    for (int i = 0; i < blueprint.Parameters.Length; i++)
                    {
                        var parameter = blueprint.Parameters[i];
                        var parent = new ComponentTemplate { Title = parameter.Title, Stage = stage, Weight = parameterWeights[i], OrderIndex = i };
                        moduleTemplate.ComponentTemplates.Add(parent);

                        if (parameter.Children == null) continue;

                        var childWeights = SplitWeights(parameter.Children.Length);
                        for (int j = 0; j < parameter.Children.Length; j++)
                        {
                            moduleTemplate.ComponentTemplates.Add(new ComponentTemplate
                            {
                                Title = parameter.Children[j],
                                Stage = stage,
                                Weight = childWeights[j],
                                OrderIndex = j,
                                ParentComponentTemplate = parent
                            });
                        }
                    }
                }

                template.ModuleTemplates.Add(moduleTemplate);
            }

            _context.PathwayTemplates.Add(template);
            await _context.SaveChangesAsync();

            // Badge templates: module badges reference the template module (translated to the real module when a pathway is created)
            var moduleTemplates = template.ModuleTemplates.OrderBy(m => m.OrderIndex).ToList();
            for (int order = 0; order < moduleTemplates.Count; order++)
            {
                var blueprint = ModuleCatalog[plan.ModuleIndexes[order]];
                _context.BadgeTemplates.Add(new BadgeTemplate
                {
                    PathwayTemplateId = template.Id,
                    Name = blueprint.BadgeName,
                    Description = $"Concluíste o módulo \"{blueprint.Title}\" com pelo menos 65% das práticas bem avaliadas.",
                    Icon = blueprint.BadgeIcon,
                    Tier = blueprint.BadgeTier,
                    TriggerType = BadgeTriggerType.ModuleCompletion,
                    TriggerValue = moduleTemplates[order].Id.ToString()
                });
            }

            _context.BadgeTemplates.Add(new BadgeTemplate
            {
                PathwayTemplateId = template.Id,
                Name = "Excelência Clínica",
                Description = "Obtiveste pelo menos 5 avaliações \"Consistente\" neste percurso.",
                Icon = "bi-star-fill",
                Tier = BadgeTier.Epic,
                TriggerType = BadgeTriggerType.ExcellenceGrade,
                TriggerValue = "5"
            });
            _context.BadgeTemplates.Add(new BadgeTemplate
            {
                PathwayTemplateId = template.Id,
                Name = "Percurso Concluído",
                Description = "Concluíste todas as práticas do percurso.",
                Icon = "bi-trophy-fill",
                Tier = BadgeTier.Legendary,
                TriggerType = BadgeTriggerType.PathwayMilestone,
                TriggerValue = "100"
            });
            await _context.SaveChangesAsync();

            return template.Id;
        }

        /// <summary>
        /// What the supervisor does in the builder: consecutive date ranges for the module's practical stages
        /// </summary>
        private static void SetStageDates(Module module, DateTime moduleStart)
        {
            var stageStart = moduleStart;
            var timelines = module.StageTimelines!.OrderBy(t => t.Stage).ToList();
            for (int i = 0; i < timelines.Count; i++)
            {
                var length = StageLengthDays[Math.Min(i, StageLengthDays.Length - 1)];
                timelines[i].StartDate = stageStart;
                timelines[i].EndDate = stageStart.AddDays(length - 1);
                stageStart = stageStart.AddDays(length);
            }
        }

        /// <summary>
        /// Splits 100 into <paramref name="count"/> weights with at most 2 decimals, the last one taking the remainder
        /// (same rounding as the builder's auto-distribution, e.g. 33.33 / 33.33 / 33.34)
        /// </summary>
        private static float[] SplitWeights(int count)
        {
            var split = (float)Math.Round(100.0 / count, 2);
            var weights = Enumerable.Repeat(split, count).ToArray();
            weights[^1] = (float)Math.Round(100.0 - split * (count - 1), 2);
            return weights;
        }

        /// <summary>
        /// Finished stages are graded, the current stage is partly graded, future stages are left pending.
        /// Observation stages are a checklist (ticked = Consistente); practice stages get one of the four grades.
        /// </summary>
        private ComponentEvaluation? Evaluate(ModuleComponent component, Module module, Enrollment enrollment, SkillProfile skill, bool forceFinished)
        {
            var timeline = module.StageTimelines!.First(t => t.Stage == component.Stage);
            var stageStart = timeline.StartDate!.Value;
            var stageEnd = timeline.EndDate!.Value;

            bool isFinished = forceFinished || stageEnd < _today;
            if (!isFinished && (stageStart > _today || _random.Next(2) == 0)) return null;

            ComponentStatus status;
            if (component.Stage is ModuleStage.ObservacaoPassiva or ModuleStage.ObservacaoParticipada)
            {
                // Unticked items simply have no evaluation
                if (_random.Next(100) >= skill.ObservationTicked) return null;
                status = ComponentStatus.Consistente;
            }
            else
            {
                status = skill.PickGrade(_random);
            }

            var lastDay = stageEnd < _today ? stageEnd : _today;
            var span = Math.Max(0, (lastDay - stageStart).Days);
            var evaluatedAt = stageStart.AddDays(_random.Next(span + 1)).AddHours(9 + _random.Next(9));
            if (evaluatedAt > DateTime.Now) evaluatedAt = DateTime.Now.AddMinutes(-_random.Next(30, 240));

            return new ComponentEvaluation
            {
                Enrollment = enrollment,
                ModuleComponentId = component.Id,
                Status = status,
                EvaluatedAt = evaluatedAt.ToUniversalTime() // the API stores UTC (DateTime.UtcNow)
            };
        }

        private Notification NewNotification(User receiver, User sender, DateTime createdAt, string title, string message, string targetUrl) => new()
        {
            ReceiverId = receiver.Id,
            SenderId = sender.Id,
            Title = title,
            Message = message,
            TargetUrl = targetUrl,
            CreatedAt = createdAt,
            IsRead = createdAt < _today.AddDays(-7) || _random.Next(2) == 0
        };

        private static User NewUser(string fullName, UserRole role, string passwordHash) => new()
        {
            FullName = fullName,
            Email = ToEmail(fullName),
            Password = passwordHash,
            Role = role
        };

        /// <summary>
        /// "João Pedro Carvalho" -> "joao.carvalho@gamp.test"
        /// </summary>
        private static string ToEmail(string fullName)
        {
            var names = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var local = $"{names[0]}.{names[^1]}".ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var ascii = new string(local.Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray());
            return $"{ascii}@{TestEmailDomain}";
        }

        #endregion

        /// <summary>
        /// Three requests on different enrollments: one pending, one approved with a shorter date than asked, one rejected
        /// </summary>
        private async Task<int> SeedExtensionRequestsAsync(List<ExtensionCandidate> candidates)
        {
            var service = new ExtensionRequestService(_context);
            var picked = candidates.GroupBy(c => c.EnrollmentId).Select(g => g.First()).Take(3).ToList();
            var reasons = new[] { "O estudante esteve dois turnos de baixa.", "Faltaram cirurgias programadas nesta semana.", "Pedido do serviço por falta de casos." };

            for (int i = 0; i < picked.Count; i++)
            {
                var c = picked[i];
                var end = await _context.ModuleStageTimelines
                    .Where(t => t.ModuleId == c.ModuleId && t.Stage == c.Stage)
                    .Select(t => t.EndDate!.Value)
                    .SingleAsync();

                var (request, _) = await service.CreateAsync(new ExtensionRequestCreateDto
                {
                    EnrollmentId = c.EnrollmentId,
                    ModuleId = c.ModuleId,
                    Stage = c.Stage,
                    RequestedEndDate = end.AddDays(6),
                    Reason = reasons[i]
                }, c.SupervisorId);
                if (request == null) continue;

                if (i == 1)
                    await service.DecideAsync(request.Id, new ExtensionDecisionDto { Approve = true, EndDate = end.AddDays(3) }, c.TeacherId);
                else if (i == 2)
                    await service.DecideAsync(request.Id, new ExtensionDecisionDto { Approve = false, Note = "O estágio termina nessa semana." }, c.TeacherId);
            }

            return picked.Count;
        }

        /// <summary>
        /// Module proposals through the same services as the app, all on one module of one pathway: two supervisors
        /// propose the same idea in different words (both already sent to Support by the teacher), a third proposal still
        /// waits for the teacher, and the teacher proposes a weight change straight to Support.
        /// </summary>
        private async Task<int> SeedModuleProposalsAsync()
        {
            // Seed edits ignore stage end dates (the past date): the samples are about proposals, not about locked stages
            var asOf = new DateTime(2000, 1, 1);
            var edits = new ModuleEditService(_context);
            var proposals = new ModuleProposalService(_context);

            var enrollments = await _context.Enrollments
                .Where(e => e.SupervisorId != null)
                .OrderBy(e => e.Id)
                .Select(e => new { e.Id, e.PathwayId, SupervisorId = e.SupervisorId!.Value, e.Pathway!.ProfessorId })
                .ToListAsync();
            var group = enrollments.GroupBy(e => e.PathwayId).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (group == null || group.Count() < 2) return 0;

            var first = group.First();
            var second = group.FirstOrDefault(e => e.SupervisorId != first.SupervisorId) ?? group.ElementAt(1);
            var others = group.Where(e => e.Id != first.Id && e.Id != second.Id).ToList();
            var third = others.FirstOrDefault() ?? first;
            var fourth = others.Skip(1).FirstOrDefault() ?? second;

            // The pathway module everyone edits: the first one with graded Prática Assistida items
            var originalId = await _context.Modules
                .Where(m => m.PathwayId == first.PathwayId && m.Components.Count(c => c.Stage == ModuleStage.PraticaAssistida && c.Weight > 0 && c.ParentComponentId == null) >= 2)
                .OrderBy(m => m.OrderIndex).Select(m => (int?)m.Id).FirstOrDefaultAsync();
            if (originalId == null) return 0;

            async Task<int?> CopyOf(int enrollmentId) => await _context.EnrollmentModules
                .Where(em => em.EnrollmentId == enrollmentId && em.Module!.OriginalModuleId == originalId)
                .Select(em => (int?)em.ModuleId).FirstOrDefaultAsync();

            async Task<int?> EditAndProposeAsync(int enrollmentId, Editor editor, Action<StageTreeDto> change)
            {
                var moduleId = await CopyOf(enrollmentId);
                if (moduleId == null) return null;
                var tree = await edits.LoadAsync(enrollmentId, moduleId.Value, editor, asOf);
                var stage = tree?.Stages.FirstOrDefault(s => s.Stage == ModuleStage.PraticaAssistida);
                if (tree == null || stage == null || stage.Items.Count(i => i.Weight > 0) < 2) return null;

                change(stage);
                if (await edits.SaveAsync(enrollmentId, moduleId.Value, tree, editor, asOf) != null) return null;
                return (await proposals.ProposeAsync(enrollmentId, moduleId.Value, editor)).Id;
            }

            ItemTreeDto Item(string title, params string[] children) =>
                new() { Title = title, Children = children.Select(c => new ItemTreeDto { Title = c }).ToList() };

            var count = 0;
            var p1 = await EditAndProposeAsync(first.Id, new Editor(first.SupervisorId, UserRole.Supervisor),
                s => s.Items[0].Children.Add(Item("Confirmar a contagem em voz alta")));
            if (p1 != null) { count++; await proposals.ForwardAsync(p1.Value, "Faz sentido para todos os blocos.", first.ProfessorId); }

            var p2 = await EditAndProposeAsync(second.Id, new Editor(second.SupervisorId, UserRole.Supervisor), s =>
            {
                s.Items[0].Children.Add(Item("Contar as compressas em voz alta"));
                s.Items.Add(Item("Segurança do doente", "Verificar a pulseira de identificação"));
            });
            if (p2 != null) { count++; await proposals.ForwardAsync(p2.Value, null, second.ProfessorId); }

            var p3 = await EditAndProposeAsync(third.Id, new Editor(third.SupervisorId, UserRole.Supervisor),
                s => s.Items.Add(Item("Comunicação com a equipa")));
            if (p3 != null) count++;

            var p4 = await EditAndProposeAsync(fourth.Id, new Editor(fourth.ProfessorId, UserRole.Teacher), s =>
            {
                var graded = s.Items.Where(i => i.Weight > 0).ToList();
                var shift = Math.Min(10f, graded[1].Weight);
                graded[0].Weight += shift;
                graded[1].Weight -= shift;
            });
            if (p4 != null) count++;

            return count;
        }

        #region Test data

        private static readonly string[] SupportNames =
        {
            "Suporte Técnico"
        };

        private static readonly string[] TeacherNames =
        {
            "Ana Margarida Ferreira",
            "João Pedro Carvalho"
        };

        private static readonly string[] SupervisorNames =
        {
            "Rui Manuel Sousa",
            "Catarina Isabel Lopes",
            "Miguel Ângelo Ribeiro",
            "Sofia Alexandra Martins",
            "Tiago Filipe Gonçalves"
        };

        private static readonly string[] StudentNames =
        {
            "Beatriz Oliveira Santos", "Diogo Miguel Costa", "Inês Rodrigues Pereira", "Francisco José Almeida",
            "Mariana Sofia Fernandes", "Gonçalo Nuno Marques", "Leonor Cardoso Pinto", "Rodrigo André Teixeira",
            "Matilde Correia Mendes", "Tomás Henrique Nunes", "Carolina Vieira Moreira", "Duarte Ricardo Rocha",
            "Joana Filipa Monteiro", "Afonso Luís Barbosa", "Rita Isabel Fonseca", "Martim Alexandre Coelho",
            "Sara Cristina Machado", "Guilherme Paulo Antunes", "Marta Raquel Cunha", "Pedro Miguel Azevedo"
        };

        /// <summary>
        /// The admins' Pathway Templates ("Moldes"); ModuleIndexes point into <see cref="ModuleCatalog"/>
        /// </summary>
        private static readonly TemplatePlan[] TemplatePlans =
        {
            new("Molde — Bloco Operatório", "Acolhimento, instrumentação e circulação em bloco operatório.", new[] { 0, 2, 3 }),
            new("Molde — Anestesiologia", "Enfermagem de anestesia e cuidados pós-anestésicos.", new[] { 0, 1, 4 }),
            new("Molde — Cirurgia Geral", "Percurso completo em bloco de cirurgia geral.", new[] { 0, 2, 3, 4 }),
            new("Molde — Recobro (UCPA)", "Estágio curto na Unidade de Cuidados Pós-Anestésicos.", new[] { 0, 4 }),
            new("Molde — Ortopedia", "Acolhimento e instrumentação em cirurgia ortopédica.", new[] { 0, 2 })
        };

        /// <summary>
        /// Teachers' pathways, each created from a template. Start offsets are relative to today,
        /// so the data always has past, current and future pathways. SupervisorIndex is the first of the two
        /// supervisors who share the pathway's students; UnassignedStudentIndexes are left without a supervisor.
        /// </summary>
        private static readonly PathwayPlan[] PathwayPlans =
        {
            new("Estágio em Bloco Operatório — Hospital de Braga", 0, 0, 0, -45, false, new[] { 0, 1, 2, 3 }, new[] { 3 }),
            new("Estágio em Anestesiologia — ULS Santo António", 1, 1, 1, -25, false, new[] { 4, 5, 6, 7 }, Array.Empty<int>()),
            new("Estágio em Cirurgia Geral — ULS São João", 0, 2, 2, -70, false, new[] { 8, 9, 10, 11 }, Array.Empty<int>()),
            new("Estágio em Recobro (UCPA) — Hospital de Guimarães", 1, 3, 3, 10, false, new[] { 12, 13, 14, 15 }, Array.Empty<int>()),
            new("Estágio em Ortopedia — ULS Alto Minho", 0, 4, 4, -50, false, new[] { 16, 17, 18, 19 }, Array.Empty<int>()),
            new("Estágio em Ortopedia — Turno de Inverno", 1, 4, 4, 5, false, new[] { 1, 19 }, new[] { 19 }),
            new("Estágio em Bloco Operatório — 2.º Semestre 2025/26", 0, 0, 0, -200, true, new[] { 0, 4, 8, 12, 16 }, Array.Empty<int>())
        };

        /// <summary>
        /// Each module: theory items, then the parameters that are copied into all 4 practical stages
        /// </summary>
        private static readonly ModuleBlueprint[] ModuleCatalog =
        {
            new("Acolhimento e Normas do Serviço", "Primeiros Passos", "bi-door-open-fill", BadgeTier.Common,
                new TheoryBlueprint[]
                {
                    new("Manual de Acolhimento", "Leitura do manual de acolhimento do serviço."),
                    new("Normas de Prevenção e Controlo de Infeção", "Circular normativa do serviço sobre precauções básicas.")
                },
                new ParameterBlueprint[]
                {
                    new("Higienização cirúrgica das mãos"),
                    new("Utilização de equipamento de proteção individual"),
                    new("Circuito do doente no bloco operatório")
                }),
            new("Enfermagem de Anestesia", "Guardião da Anestesia", "bi-heart-pulse-fill", BadgeTier.Rare,
                new TheoryBlueprint[]
                {
                    new("Farmacologia anestésica", "Fármacos de indução, manutenção e emergência.")
                },
                new ParameterBlueprint[]
                {
                    new("Preparação do posto de anestesia"),
                    new("Monitorização hemodinâmica"),
                    new("Apoio à indução anestésica"),
                    new("Registos clínicos (SClínico)", new[]
                    {
                        "Regista diagnósticos de enfermagem",
                        "Regista atitudes terapêuticas",
                        "Regista sinais vitais e glicemia capilar"
                    })
                }),
            new("Enfermagem de Instrumentação", "Mãos de Instrumentista", "bi-scissors", BadgeTier.Uncommon,
                new TheoryBlueprint[]
                {
                    new("Instrumental cirúrgico básico", "Identificação e manuseamento do instrumental mais usado.")
                },
                new ParameterBlueprint[]
                {
                    new("Organização da mesa operatória"),
                    new("Contagem de compressas e instrumental"),
                    new("Instrumentação cirúrgica"),
                    new("Lista de verificação de segurança cirúrgica")
                }),
            new("Enfermagem de Circulação", "Circulante Exemplar", "bi-arrow-repeat", BadgeTier.Uncommon,
                new TheoryBlueprint[]
                {
                    new("Posicionamento cirúrgico do doente", "Posições cirúrgicas e prevenção de lesões.")
                },
                new ParameterBlueprint[]
                {
                    new("Acolhimento do doente na sala"),
                    new("Posicionamento do doente"),
                    new("Gestão de material e consumíveis (Ghaf)", new[]
                    {
                        "Efetua débitos ao armazém",
                        "Efetua devoluções ao armazém"
                    })
                }),
            new("Unidade de Cuidados Pós-Anestésicos (UCPA)", "Vigilante do Recobro", "bi-eye-fill", BadgeTier.Rare,
                new TheoryBlueprint[]
                {
                    new("Escala de Aldrete e critérios de alta", "Avaliação do doente no recobro.")
                },
                new ParameterBlueprint[]
                {
                    new("Receção do doente no recobro"),
                    new("Avaliação e controlo da dor pós-operatória"),
                    new("Preparação da alta da UCPA")
                })
        };

        /// <summary>
        /// Chances (%) of Consistente, AcimaDaMedia, AbaixoDaMedia and Inconsistente for each kind of student,
        /// and the chance (%) of each observation checklist item being ticked
        /// </summary>
        private static readonly SkillProfile[] SkillProfiles =
        {
            new(60, 30, 8, 2, 95),   // strong
            new(35, 40, 20, 5, 85),  // good
            new(15, 35, 35, 15, 70), // average
            new(5, 20, 40, 35, 55)   // struggling
        };

        #endregion

        #region Types

        private record TemplatePlan(string Title, string Description, int[] ModuleIndexes);

        private record PathwayPlan(string Title, int TeacherIndex, int SupervisorIndex, int TemplateIndex, int StartOffsetDays,
            bool IsArchived, int[] StudentIndexes, int[] UnassignedStudentIndexes);

        private record ExtensionCandidate(int EnrollmentId, int ModuleId, ModuleStage Stage, int SupervisorId, int TeacherId);

        private record ModuleBlueprint(string Title, string BadgeName, string BadgeIcon, BadgeTier BadgeTier, TheoryBlueprint[] Theory, ParameterBlueprint[] Parameters);

        private record TheoryBlueprint(string Title, string? Description = null);

        private record ParameterBlueprint(string Title, string[]? Children = null);

        private record SkillProfile(int Consistente, int AcimaDaMedia, int AbaixoDaMedia, int Inconsistente, int ObservationTicked)
        {
            public ComponentStatus PickGrade(Random random)
            {
                int roll = random.Next(Consistente + AcimaDaMedia + AbaixoDaMedia + Inconsistente);
                if ((roll -= Consistente) < 0) return ComponentStatus.Consistente;
                if ((roll -= AcimaDaMedia) < 0) return ComponentStatus.AcimaDaMedia;
                if (roll - AbaixoDaMedia < 0) return ComponentStatus.AbaixoDaMedia;
                return ComponentStatus.Inconsistente;
            }
        }

        #endregion
    }

    public class SeedSummary
    {
        public int Support { get; set; }
        public int Teachers { get; set; }
        public int Supervisors { get; set; }
        public int Students { get; set; }
        public int Templates { get; set; }
        public int Pathways { get; set; }
        public int Enrollments { get; set; }
        public int WithoutSupervisor { get; set; }
        public int ExtensionRequests { get; set; }
        public int ModuleProposals { get; set; }
        public int Evaluations { get; set; }
        public int Badges { get; set; }
        public int BadgesEarned { get; set; }
        public string Password { get; set; } = string.Empty;

        public override string ToString() =>
            $"{Support} support, {Teachers} teachers, {Supervisors} supervisors, {Students} students, {Templates} templates, {Pathways} pathways, " +
            $"{Enrollments} enrollments ({WithoutSupervisor} without supervisor), {Evaluations} evaluations, " +
            $"{ExtensionRequests} extension requests, {ModuleProposals} module proposals, {BadgesEarned}/{Badges} badges earned";
    }
}

using System.Xml.Linq;
using UmlModeler.Core;

namespace UmlModeler.Services;

/// <summary>
/// Egyszerűsített UML 2.5 / XMI 2.5 export, hogy a modell más UML-eszközökkel
/// (pl. Modelio, Papyrus, StarUML) is megnyitható legyen.
/// </summary>
public static class XmiExporter
{
    private static readonly XNamespace Xmi = "http://www.omg.org/spec/XMI/20131001";
    private static readonly XNamespace Uml = "http://www.omg.org/spec/UML/20131001";
    private const string PrimitiveTypes = "http://www.omg.org/spec/UML/20131001/PrimitiveTypes.xmi#";

    public static void Export(UmlModel model, string path) => ToXml(model).Save(path);

    public static XDocument ToXml(UmlModel model)
    {
        var umlModel = new XElement(Uml + "Model",
            new XAttribute(Xmi + "type", "uml:Model"),
            new XAttribute(Xmi + "id", "model"),
            new XAttribute("name", model.Name));

        foreach (var c in model.Classes)
            umlModel.Add(ClassElement(model, c));

        foreach (var r in model.Relationships)
        {
            var el = RelationshipElement(model, r);
            if (el != null) umlModel.Add(el);
        }

        foreach (var m in model.StateMachines)
            umlModel.Add(StateMachineElement(m));

        foreach (var d in model.SequenceDiagrams)
            umlModel.Add(InteractionElement(model, d));

        foreach (var a in model.Activities)
            umlModel.Add(ActivityElement(a));

        var root = new XElement(Xmi + "XMI",
            new XAttribute(XNamespace.Xmlns + "xmi", Xmi),
            new XAttribute(XNamespace.Xmlns + "uml", Uml),
            umlModel);

        return new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
    }

    private static XElement ClassElement(UmlModel model, UmlClass c)
    {
        var type = c.Kind switch
        {
            ClassKind.Interface => "uml:Interface",
            ClassKind.Enumeration => "uml:Enumeration",
            _ => "uml:Class"
        };
        var el = new XElement("packagedElement",
            new XAttribute(Xmi + "type", type),
            new XAttribute(Xmi + "id", c.Id),
            new XAttribute("name", c.Name));
        if (c.Kind == ClassKind.AbstractClass) el.Add(new XAttribute("isAbstract", "true"));

        if (!string.IsNullOrWhiteSpace(c.Documentation))
            el.Add(new XElement("ownedComment",
                new XAttribute(Xmi + "id", c.Id + "_doc"),
                new XElement("body", c.Documentation)));

        foreach (var r in model.Relationships.Where(r => r.SourceId == c.Id))
        {
            if (r.Kind == RelationshipKind.Generalization)
                el.Add(new XElement("generalization",
                    new XAttribute(Xmi + "id", r.Id),
                    new XAttribute("general", r.TargetId)));
            else if (r.Kind == RelationshipKind.Realization)
                el.Add(new XElement("interfaceRealization",
                    new XAttribute(Xmi + "id", r.Id),
                    new XAttribute("client", c.Id),
                    new XAttribute("supplier", r.TargetId),
                    new XAttribute("contract", r.TargetId)));
        }

        int i = 0;
        foreach (var a in c.Attributes)
        {
            i++;
            if (c.Kind == ClassKind.Enumeration)
            {
                el.Add(new XElement("ownedLiteral",
                    new XAttribute(Xmi + "id", $"{c.Id}_lit{i}"),
                    new XAttribute("name", a.Name)));
                continue;
            }
            var attr = new XElement("ownedAttribute",
                new XAttribute(Xmi + "id", $"{c.Id}_attr{i}"),
                new XAttribute("name", a.Name),
                new XAttribute("visibility", VisibilityName(a.Visibility)));
            if (a.IsStatic) attr.Add(new XAttribute("isStatic", "true"));
            AddType(model, attr, a.Type);
            el.Add(attr);
        }

        int j = 0;
        foreach (var o in c.Operations)
        {
            j++;
            var op = new XElement("ownedOperation",
                new XAttribute(Xmi + "id", $"{c.Id}_op{j}"),
                new XAttribute("name", o.Name),
                new XAttribute("visibility", VisibilityName(o.Visibility)));
            if (o.IsStatic) op.Add(new XAttribute("isStatic", "true"));
            if (o.IsAbstract) op.Add(new XAttribute("isAbstract", "true"));

            int k = 0;
            foreach (var p in ParseParameters(o.Parameters))
            {
                k++;
                var param = new XElement("ownedParameter",
                    new XAttribute(Xmi + "id", $"{c.Id}_op{j}_p{k}"),
                    new XAttribute("name", p.Name));
                AddType(model, param, p.Type);
                op.Add(param);
            }
            var ret = UmlFormat.ReturnType(o);
            if (ret != "void")
            {
                var retParam = new XElement("ownedParameter",
                    new XAttribute(Xmi + "id", $"{c.Id}_op{j}_ret"),
                    new XAttribute("direction", "return"));
                AddType(model, retParam, ret);
                op.Add(retParam);
            }
            el.Add(op);
        }
        return el;
    }

    private static XElement? RelationshipElement(UmlModel model, UmlRelationship r)
    {
        switch (r.Kind)
        {
            case RelationshipKind.Dependency:
                return new XElement("packagedElement",
                    new XAttribute(Xmi + "type", "uml:Dependency"),
                    new XAttribute(Xmi + "id", r.Id),
                    new XAttribute("name", r.Name),
                    new XAttribute("client", r.SourceId),
                    new XAttribute("supplier", r.TargetId));

            case RelationshipKind.Association:
            case RelationshipKind.Aggregation:
            case RelationshipKind.Composition:
                var srcEnd = new XElement("ownedEnd",
                    new XAttribute(Xmi + "id", r.Id + "_src"),
                    new XAttribute("type", r.SourceId),
                    new XAttribute("association", r.Id));
                // Az aggregáció jelölése a rész típusú végen áll (amelyet az egész birtokol).
                var tgtEnd = new XElement("ownedEnd",
                    new XAttribute(Xmi + "id", r.Id + "_tgt"),
                    new XAttribute("type", r.TargetId),
                    new XAttribute("association", r.Id));
                if (r.Kind == RelationshipKind.Aggregation) tgtEnd.Add(new XAttribute("aggregation", "shared"));
                if (r.Kind == RelationshipKind.Composition) tgtEnd.Add(new XAttribute("aggregation", "composite"));
                AddMultiplicity(srcEnd, r.SourceMultiplicity, r.Id + "_src");
                AddMultiplicity(tgtEnd, r.TargetMultiplicity, r.Id + "_tgt");
                return new XElement("packagedElement",
                    new XAttribute(Xmi + "type", "uml:Association"),
                    new XAttribute(Xmi + "id", r.Id),
                    new XAttribute("name", r.Name),
                    new XAttribute("memberEnd", $"{r.Id}_src {r.Id}_tgt"),
                    new XAttribute("navigableOwnedEnd", r.IsBidirectional ? $"{r.Id}_src {r.Id}_tgt" : $"{r.Id}_tgt"),
                    srcEnd, tgtEnd);

            default:
                return null; // öröklés és megvalósítás az osztályon belül szerepel
        }
    }

    private static XElement StateMachineElement(UmlStateMachine m)
    {
        var element = new XElement("packagedElement",
            new XAttribute(Xmi + "type", "uml:StateMachine"),
            new XAttribute(Xmi + "id", m.Id),
            new XAttribute("name", m.Name));
        if (!string.IsNullOrWhiteSpace(m.ContextClassId))
            element.Add(new XAttribute("context", m.ContextClassId));

        // A legfelső régió tartalmazza az összes átmenetet (egyszerűsítés); az állapotok egymásba ágyazott régiókban.
        var region = RegionElement(m, null, m.Id + "_region", new HashSet<string>());
        foreach (var t in m.Transitions)
            region.Add(TransitionElement(t));
        element.Add(region);
        return element;
    }

    private static XElement RegionElement(UmlStateMachine m, UmlState? owner, string id, HashSet<string> visited, int regionIndex = 0)
    {
        var region = new XElement("region",
            new XAttribute(Xmi + "id", id),
            new XAttribute("name", owner == null ? "region" : $"{owner.Name}_region{regionIndex + 1}"));
        var members = owner == null
            ? m.ChildrenOf(null)
            : m.ChildrenOf(owner, regionIndex).Where(s => !UmlStateMachine.IsConnectionPoint(s));
        foreach (var s in members)
            if (visited.Add(s.Id)) region.Add(VertexElement(m, s, visited)); // körkörös hierarchia ellen
        return region;
    }

    private static XElement VertexElement(UmlStateMachine m, UmlState s, HashSet<string> visited)
    {
        var vertex = new XElement("subvertex",
            new XAttribute(Xmi + "id", s.Id),
            new XAttribute("name", s.Name));
        switch (s.Kind)
        {
            case StateKind.Initial:
                vertex.Add(new XAttribute(Xmi + "type", "uml:Pseudostate"), new XAttribute("kind", "initial"));
                break;
            case StateKind.Choice:
                vertex.Add(new XAttribute(Xmi + "type", "uml:Pseudostate"), new XAttribute("kind", "choice"));
                break;
            case StateKind.ShallowHistory:
                vertex.Add(new XAttribute(Xmi + "type", "uml:Pseudostate"), new XAttribute("kind", "shallowHistory"));
                break;
            case StateKind.DeepHistory:
                vertex.Add(new XAttribute(Xmi + "type", "uml:Pseudostate"), new XAttribute("kind", "deepHistory"));
                break;
            case StateKind.Fork:
                vertex.Add(new XAttribute(Xmi + "type", "uml:Pseudostate"), new XAttribute("kind", "fork"));
                break;
            case StateKind.Join:
                vertex.Add(new XAttribute(Xmi + "type", "uml:Pseudostate"), new XAttribute("kind", "join"));
                break;
            case StateKind.EntryPoint:
            case StateKind.ExitPoint:
                // Csak akkor kerül ide, ha nincs összetett szülője (hibás modell); egyébként connectionPoint.
                vertex.Add(new XAttribute(Xmi + "type", "uml:Pseudostate"),
                    new XAttribute("kind", s.Kind == StateKind.EntryPoint ? "entryPoint" : "exitPoint"));
                break;
            case StateKind.Final:
                vertex.Add(new XAttribute(Xmi + "type", "uml:FinalState"));
                break;
            default:
                vertex.Add(new XAttribute(Xmi + "type", "uml:State"));
                AddBehavior(vertex, "entry", s.EntryAction, s.Id + "_entry");
                AddBehavior(vertex, "doActivity", s.DoActivity, s.Id + "_do");
                AddBehavior(vertex, "exit", s.ExitAction, s.Id + "_exit");
                if (m.IsComposite(s))
                {
                    // Belépési/kilépési pontok: az összetett állapot kapcsolódási pontjai
                    foreach (var cp in m.ChildrenOf(s).Where(UmlStateMachine.IsConnectionPoint))
                    {
                        if (!visited.Add(cp.Id)) continue;
                        vertex.Add(new XElement("connectionPoint",
                            new XAttribute(Xmi + "type", "uml:Pseudostate"),
                            new XAttribute(Xmi + "id", cp.Id),
                            new XAttribute("name", cp.Name),
                            new XAttribute("kind", cp.Kind == StateKind.EntryPoint ? "entryPoint" : "exitPoint")));
                    }
                    for (int r = 0; r < Math.Max(1, s.RegionCount); r++)
                        vertex.Add(RegionElement(m, s, $"{s.Id}_region{r + 1}", visited, r));
                }
                break;
        }
        return vertex;
    }

    private static XElement TransitionElement(UmlTransition t)
    {
        var transition = new XElement("transition",
            new XAttribute(Xmi + "id", t.Id),
            new XAttribute("name", UmlFormat.TransitionLabel(t)),
            new XAttribute("source", t.SourceId),
            new XAttribute("target", t.TargetId));
        if (!string.IsNullOrWhiteSpace(t.Trigger))
            transition.Add(new XElement("trigger",
                new XAttribute(Xmi + "id", t.Id + "_trigger"),
                new XAttribute("name", t.Trigger.Trim())));
        if (!string.IsNullOrWhiteSpace(t.Guard))
            transition.Add(new XElement("guard",
                new XAttribute(Xmi + "type", "uml:Constraint"),
                new XAttribute(Xmi + "id", t.Id + "_guard"),
                new XElement("specification",
                    new XAttribute(Xmi + "type", "uml:OpaqueExpression"),
                    new XAttribute(Xmi + "id", t.Id + "_guardspec"),
                    new XElement("body", t.Guard.Trim()))));
        AddBehavior(transition, "effect", t.Effect, t.Id + "_effect");
        return transition;
    }

    /// <summary>
    /// Szekvenciadiagram → uml:Interaction (életvonalak, üzenetek, és üzenetenként
    /// egy küldési és egy fogadási előfordulás). A kombinált fragmensek egyszerűsítve, operandusok nélkül.
    /// </summary>
    private static XElement InteractionElement(UmlModel model, UmlSequenceDiagram d)
    {
        var interaction = new XElement("packagedElement",
            new XAttribute(Xmi + "type", "uml:Interaction"),
            new XAttribute(Xmi + "id", d.Id),
            new XAttribute("name", d.Name));

        foreach (var l in d.Lifelines)
        {
            var lifeline = new XElement("lifeline",
                new XAttribute(Xmi + "id", l.Id),
                new XAttribute("name", UmlFormat.Lifeline(l, model)));
            interaction.Add(lifeline);
        }

        foreach (var m in d.Messages)
        {
            interaction.Add(new XElement("fragment",
                new XAttribute(Xmi + "type", "uml:MessageOccurrenceSpecification"),
                new XAttribute(Xmi + "id", m.Id + "_send"),
                new XAttribute("covered", m.SourceId),
                new XAttribute("message", m.Id)));
            interaction.Add(new XElement("fragment",
                new XAttribute(Xmi + "type", m.Kind == MessageKind.Destroy ? "uml:DestructionOccurrenceSpecification" : "uml:MessageOccurrenceSpecification"),
                new XAttribute(Xmi + "id", m.Id + "_recv"),
                new XAttribute("covered", m.TargetId),
                new XAttribute("message", m.Id)));
        }

        foreach (var f in d.Fragments)
        {
            var range = d.RangeOf(f);
            if (range == null) continue;
            var covered = d.Messages.Skip(range.Value.Start).Take(range.Value.End - range.Value.Start + 1)
                .SelectMany(m => new[] { m.SourceId, m.TargetId }).Distinct();
            var fragment = new XElement("fragment",
                new XAttribute(Xmi + "type", "uml:CombinedFragment"),
                new XAttribute(Xmi + "id", f.Id),
                new XAttribute("interactionOperator", UmlFormat.Keyword(f.Kind)),
                new XAttribute("covered", string.Join(" ", covered)));
            var operand = new XElement("operand",
                new XAttribute(Xmi + "id", f.Id + "_op1"));
            if (!string.IsNullOrWhiteSpace(f.Condition))
                operand.Add(new XElement("guard",
                    new XAttribute(Xmi + "type", "uml:InteractionConstraint"),
                    new XAttribute(Xmi + "id", f.Id + "_guard1"),
                    new XElement("specification",
                        new XAttribute(Xmi + "type", "uml:OpaqueExpression"),
                        new XAttribute(Xmi + "id", f.Id + "_spec1"),
                        new XElement("body", f.Condition.Trim()))));
            fragment.Add(operand);
            int operandNumber = 1;
            foreach (var extra in f.Operands)
            {
                operandNumber++;
                var extraOperand = new XElement("operand", new XAttribute(Xmi + "id", $"{f.Id}_op{operandNumber}"));
                if (!string.IsNullOrWhiteSpace(extra.Guard))
                    extraOperand.Add(new XElement("guard",
                        new XAttribute(Xmi + "type", "uml:InteractionConstraint"),
                        new XAttribute(Xmi + "id", $"{f.Id}_guard{operandNumber}"),
                        new XElement("specification",
                            new XAttribute(Xmi + "type", "uml:OpaqueExpression"),
                            new XAttribute(Xmi + "id", $"{f.Id}_spec{operandNumber}"),
                            new XElement("body", extra.Guard.Trim()))));
                fragment.Add(extraOperand);
            }
            interaction.Add(fragment);
        }

        foreach (var m in d.Messages)
        {
            var sort = m.Kind switch
            {
                MessageKind.Asynchronous => "asynchCall",
                MessageKind.Reply => "reply",
                MessageKind.Create => "createMessage",
                MessageKind.Destroy => "deleteMessage",
                _ => "synchCall"
            };
            interaction.Add(new XElement("message",
                new XAttribute(Xmi + "id", m.Id),
                new XAttribute("name", m.Name ?? ""),
                new XAttribute("messageSort", sort),
                new XAttribute("sendEvent", m.Id + "_send"),
                new XAttribute("receiveEvent", m.Id + "_recv")));
        }

        return interaction;
    }

    private static XElement ActivityElement(UmlActivity a)
    {
        var activity = new XElement("packagedElement",
            new XAttribute(Xmi + "type", "uml:Activity"),
            new XAttribute(Xmi + "id", a.Id),
            new XAttribute("name", a.Name));

        foreach (var p in a.Partitions)
        {
            var nodeIds = a.Nodes.Where(n => ReferenceEquals(a.PartitionAt(n.X + 10), p)).Select(n => n.Id);
            activity.Add(new XElement("group",
                new XAttribute(Xmi + "type", "uml:ActivityPartition"),
                new XAttribute(Xmi + "id", p.Id),
                new XAttribute("name", p.Name),
                new XAttribute("node", string.Join(" ", nodeIds))));
        }

        foreach (var n in a.Nodes)
        {
            var type = n.Kind switch
            {
                ActivityNodeKind.Initial => "uml:InitialNode",
                ActivityNodeKind.Object => "uml:CentralBufferNode",
                ActivityNodeKind.Decision => "uml:DecisionNode",
                ActivityNodeKind.Merge => "uml:MergeNode",
                ActivityNodeKind.Fork => "uml:ForkNode",
                ActivityNodeKind.Join => "uml:JoinNode",
                ActivityNodeKind.Final => "uml:ActivityFinalNode",
                ActivityNodeKind.FlowFinal => "uml:FlowFinalNode",
                ActivityNodeKind.SendSignal => "uml:SendSignalAction",
                ActivityNodeKind.AcceptEvent => "uml:AcceptEventAction",
                ActivityNodeKind.TimeEvent => "uml:AcceptEventAction",
                _ => "uml:OpaqueAction"
            };
            var node = new XElement("node",
                new XAttribute(Xmi + "type", type),
                new XAttribute(Xmi + "id", n.Id),
                new XAttribute("name", n.Name));
            if (n.Kind == ActivityNodeKind.TimeEvent)
                node.Add(new XElement("trigger",
                    new XAttribute(Xmi + "id", n.Id + "_trigger"),
                    new XAttribute("name", n.Name),
                    new XAttribute("event", n.Id + "_timeEvent")));
            activity.Add(node);
        }

        foreach (var f in a.Flows)
        {
            bool objectFlow = f.Kind == ActivityFlowKind.Object ||
                              a.FindNode(f.SourceId)?.Kind == ActivityNodeKind.Object ||
                              a.FindNode(f.TargetId)?.Kind == ActivityNodeKind.Object;
            var edge = new XElement("edge",
                new XAttribute(Xmi + "type", objectFlow ? "uml:ObjectFlow" : "uml:ControlFlow"),
                new XAttribute(Xmi + "id", f.Id),
                new XAttribute("name", f.Name),
                new XAttribute("source", f.SourceId),
                new XAttribute("target", f.TargetId));
            if (!string.IsNullOrWhiteSpace(f.Guard))
                edge.Add(new XElement("guard",
                    new XAttribute(Xmi + "type", "uml:OpaqueExpression"),
                    new XAttribute(Xmi + "id", f.Id + "_guard"),
                    new XElement("body", f.Guard.Trim())));
            activity.Add(edge);
        }

        return activity;
    }

    private static void AddBehavior(XElement parent, string elementName, string? action, string id)
    {
        if (string.IsNullOrWhiteSpace(action)) return;
        parent.Add(new XElement(elementName,
            new XAttribute(Xmi + "type", "uml:OpaqueBehavior"),
            new XAttribute(Xmi + "id", id),
            new XAttribute("name", action.Trim())));
    }

    private static void AddMultiplicity(XElement end, string? multiplicity, string idPrefix)
    {
        if (string.IsNullOrWhiteSpace(multiplicity)) return;
        var parts = multiplicity.Split("..");
        var lower = parts[0].Trim();
        var upper = parts.Length > 1 ? parts[1].Trim() : lower;
        if (lower == "*") lower = "0";
        end.Add(new XElement("lowerValue",
            new XAttribute(Xmi + "type", "uml:LiteralInteger"),
            new XAttribute(Xmi + "id", idPrefix + "_lower"),
            new XAttribute("value", lower)));
        end.Add(new XElement("upperValue",
            new XAttribute(Xmi + "type", "uml:LiteralUnlimitedNatural"),
            new XAttribute(Xmi + "id", idPrefix + "_upper"),
            new XAttribute("value", upper)));
    }

    private static void AddType(UmlModel model, XElement element, string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName)) return;
        var name = typeName.Trim().TrimEnd('?');
        var cls = model.Classes.FirstOrDefault(c => c.Name == name);
        if (cls != null)
        {
            element.Add(new XAttribute("type", cls.Id));
            return;
        }
        var primitive = name switch
        {
            "string" or "char" => "String",
            "int" or "long" or "short" or "byte" => "Integer",
            "bool" => "Boolean",
            "double" or "float" or "decimal" => "Real",
            _ => null
        };
        if (primitive != null)
            element.Add(new XElement("type",
                new XAttribute(Xmi + "type", "uml:PrimitiveType"),
                new XAttribute("href", PrimitiveTypes + primitive)));
    }

    /// <summary>"int x, string nev" → (int, x), (string, nev)</summary>
    private static IEnumerable<(string Type, string Name)> ParseParameters(string? parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters)) yield break;
        foreach (var part in parameters.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var idx = part.LastIndexOf(' ');
            if (idx <= 0) yield return (part, "p");
            else yield return (part[..idx].Trim(), part[(idx + 1)..].Trim());
        }
    }

    private static string VisibilityName(UmlVisibility v) => v switch
    {
        UmlVisibility.Public => "public",
        UmlVisibility.Private => "private",
        UmlVisibility.Protected => "protected",
        _ => "package"
    };
}

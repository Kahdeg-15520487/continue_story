import { GenerationTask, defineExtension, hook } from "@earendil-works/pi-durable";

type ToolSource = { snapshot(): { tools(): Array<{ tool: { name: string } }> } };

/**
 * Some OpenAI-compatible servers (notably TabbyAPI serving Qwen-based models)
 * return namespaced tool names such as `read.read` or `bash.bash`. The
 * harness only offers bare tool names, so an unnormalized call is rejected as
 * "Tool read.read is not available". Strip a leading namespace when the suffix
 * is a registered tool.
 */
export function normalizeToolName(name: string, known: Set<string>): string {
  if (known.has(name)) return name;
  if (!name.includes(".")) return name;
  // Namespaced forms seen from local models: read.read, namespace.read,
  // bash.exec (namespace is the tool name, method is invented).
  const parts = name.split(".").filter(Boolean);
  for (let i = parts.length - 1; i >= 0; i--) {
    if (known.has(parts[i])) return parts[i];
  }
  return name;
}

export function createToolNamesExtension(registry: ToolSource) {
  return defineExtension({
    name: "tool-names",
    hooks: [
      hook(GenerationTask, {
        afterResponse(message) {
          const known = new Set(registry.snapshot().tools().map(({ tool }) => tool.name));
          for (const block of message.content) {
            if (block.type !== "toolCall") continue;
            block.name = normalizeToolName(block.name, known);
          }
        },
      }),
    ],
  });
}

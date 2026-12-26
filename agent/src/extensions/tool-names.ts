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
  for (let dot = name.lastIndexOf("."); dot > 0; dot = name.lastIndexOf(".", dot - 1)) {
    const candidate = name.slice(dot + 1);
    if (known.has(candidate)) return candidate;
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

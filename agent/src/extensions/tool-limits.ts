import { defineExtension, wrapTool } from "@earendil-works/pi-durable";
import { createEditTool, createWriteTool } from "@earendil-works/pi-durable/tools";

/**
 * Long chapter drafts can exceed the model's per-response output limit in a
 * single tool call. The lenient JSON repair then keeps only the leading `path`
 * argument, surfacing confusing "content: missing" / "edits: missing" errors.
 * Put the size rule directly on the tool declarations so it stays visible at
 * the moment the model emits the call.
 */
export const ToolLimitsExtension = defineExtension({
  name: "tool-limits",
  wraps: [
    wrapTool(createWriteTool(), (base) => ({
      ...base,
      description: `${base.description}\n\nKeep each write call under about 1,500 words (roughly 2,000 tokens). For longer chapters, write the opening section first, then append the remaining sections with edit calls anchored on the end of the previous section. Always include both path and content.`,
    })),
    wrapTool(createEditTool(), (base) => ({
      ...base,
      description: `${base.description}\n\nAlways include path and a non-empty edits array. For long chapters, append in several edit calls of about 1,500 words or less rather than one oversized call.`,
    })),
  ],
});

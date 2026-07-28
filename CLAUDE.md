## Tests

One of the main goals of this project is to show that testing of this kind of applications can be automated correctly. I'm not concerned by C# unit tests, everyone know that this is possible, but I rather want to show that, while Flowable Enterprise is really hard to test, with this architecture it is possible to test a case/process by driving the test from C# and calling Flowable from there. Also, while it is trivial to test an Angular application, the same pattern can be used from the frontend with integration tests that run on it.

So, for each feature, always consider if those kind of tests are necessary. You can avoid unit tests in C# and Angular, unless really needed.

Also, when developing something new, always run all tests at the end.

## Main README

The main README.md must be kept to the point and easy to read. LLMs tend to generate lots of details that are actually confusing for humans. Generate all content you want while thinking, but then refine it during your thought to be able to output optimized, easy to read content. The file is read by humans.

### Other documentation files

Those are thought to be temporary, and must be authorized by the user. They can contain more details that can be useful for future development by the LLM. In that sense, those are for both humans and LLM.

## flowable-ai MCP

Always use the `flowable-ai` MCP tools when working on anything Flowable-related/
Prefer MCP lookups over guessing Flowable behavior.

**IMPORTANT:** The `flowable-ai` MCP server is developed by the user (Luciano). If you encounter any unexpected behavior, missing data, incorrect results, or suspected bugs in the MCP tools, report the issue directly to the user with full details (tool name, inputs used, actual vs. expected output). Also, the MCP is built on the documentation for Flowable 2025.2, so discrepancies are possible if the project runs on a newer version.

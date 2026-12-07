# Emit SQL literals as data, doubling SQLite's quote delimiter.
def literal: "'" + (gsub("\u0000"; "") | gsub("'"; "''")) + "'";
def visible:
  if type == "string" then .
  elif type == "array" then map(select(.type == "text") | .text) | join("\n")
  else "" end;
.[0] as $h | select($h.type == "session" and $h.cwd == $cwd and ($h.id | type == "string")) |
[.[] | select(.type == "message") | .message | select(.role == "user" or .role == "assistant") |
 (.content | visible) as $text | select($text != "") | .role + ": " + $text] | join("\n\n") as $body |
"DELETE FROM session WHERE id=\($h.id|literal) AND cwd=\($cwd|literal);",
"INSERT INTO session VALUES(\($h.id|literal),\($cwd|literal),\($body|literal));"

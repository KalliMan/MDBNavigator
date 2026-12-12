// The list (GET api/savedQueries): a preview of the text, not the text itself.
export interface SavedQuerySummary {
  id: string;
  name: string;
  // The text on one line, cut to 200 characters.
  preview: string;
  // The whole text's length in characters.
  length: number;
  updatedAtUtc: string;
}

// One query with its whole text (GET, POST and PUT api/savedQueries/{id}).
export interface SavedQuery {
  id: string;
  name: string;
  text: string;
  createdAtUtc: string;
  updatedAtUtc: string;
}

// Body of POST and PUT.
export interface SavedQueryInput {
  name: string;
  text: string;
}

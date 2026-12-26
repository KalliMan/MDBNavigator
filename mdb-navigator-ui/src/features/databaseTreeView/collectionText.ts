// The tree's texts for a MongoDB collection, whose fields are not declared anywhere: they are read from some of its documents.

// "Fields (sampled)" says that there may be more. sampleSize undefined: a table, whose columns are its own.
export function columnsFolderText(name: string, sampleSize: number | undefined): string {
  if (sampleSize === undefined) {
    return name;
  }
  return sampleSize === 0 ? `${name} (no documents)` : `${name} (sampled)`;
}

export function columnsFolderTitle(sampleSize: number | undefined): string | undefined {
  return sampleSize ? `Found in ${sampleSize} ${documents(sampleSize)} of the collection. Others can have more.` : undefined;
}

// Behind a field's type: how many of the documents have it. Nothing for a field that all have.
export function fieldShareText(sampleCount: number, sampleSize: number): string {
  return sampleCount < sampleSize ? `${sampleCount} of ${sampleSize}` : '';
}

export function fieldTitle(name: string, dataType: string, sampleCount: number, sampleSize: number): string {
  return `${name}: ${dataType}, in ${sampleCount} of ${sampleSize} sampled ${documents(sampleSize)}`;
}

function documents(count: number): string {
  return count === 1 ? 'document' : 'documents';
}

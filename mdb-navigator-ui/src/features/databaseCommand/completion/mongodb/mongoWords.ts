// The words of MongoDB's commands, for the editor's colours (mongoLanguage.ts) and its list (mongoShapes.ts). MongoWordsTests, in the server's tests, reads this file and
// compares it with what the server reads: MongoCommandReader (the methods), MongoOptions, MongoConstructors, MongoExtendedJson and MongoOperators. Change
// both together.
// A name that isn't here has no colour: a slip of the pen, or something newer than MongoDB 8.0.
const words = (list: string): readonly string[] => list.trim().split(/\s+/);

// db.getCollectionNames()
export const MONGO_DATABASE_METHODS = words('getCollection getCollectionNames getCollectionInfos stats createCollection createView');

// db.films.find(…)
export const MONGO_COLLECTION_METHODS = words(`
find findOne aggregate countDocuments estimatedDocumentCount count distinct getIndexes insertOne insertMany updateOne updateMany replaceOne
deleteOne deleteMany findOneAndUpdate findOneAndReplace findOneAndDelete createIndex dropIndex drop renameCollection`);

// After find(…).
export const MONGO_FIND_METHODS = words('sort limit skip projection hint collation maxTimeMS pretty count explain toArray');

// After aggregate(…).
export const MONGO_AGGREGATE_METHODS = words('pretty explain toArray');

// What a method takes in its last argument: { upsert: true }.
export const MONGO_OPTIONS = words(`
aggregate.allowDiskUse aggregate.maxTimeMS aggregate.collation aggregate.hint aggregate.let insertMany.ordered
updateOne.upsert updateOne.arrayFilters updateOne.collation updateOne.hint updateMany.upsert updateMany.arrayFilters updateMany.collation updateMany.hint
replaceOne.upsert replaceOne.collation replaceOne.hint
findOneAndUpdate.projection findOneAndUpdate.sort findOneAndUpdate.collation findOneAndUpdate.hint findOneAndUpdate.maxTimeMS findOneAndUpdate.upsert
findOneAndUpdate.returnDocument findOneAndUpdate.returnNewDocument findOneAndUpdate.returnOriginal findOneAndUpdate.arrayFilters
findOneAndReplace.projection findOneAndReplace.sort findOneAndReplace.collation findOneAndReplace.hint findOneAndReplace.maxTimeMS findOneAndReplace.upsert
findOneAndReplace.returnDocument findOneAndReplace.returnNewDocument findOneAndReplace.returnOriginal
findOneAndDelete.projection findOneAndDelete.sort findOneAndDelete.collation findOneAndDelete.hint findOneAndDelete.maxTimeMS
createIndex.name createIndex.unique createIndex.sparse createIndex.hidden createIndex.background createIndex.expireAfterSeconds
createIndex.partialFilterExpression createIndex.collation createIndex.weights createIndex.default_language createIndex.language_override
createIndex.wildcardProjection createIndex.bits createIndex.min createIndex.max createCollection.collation`);

// ObjectId("…"), the types that JavaScript has no literal for.
export const MONGO_CONSTRUCTORS = words(`
ObjectId ISODate Date NumberLong Long NumberInt Int32 NumberDecimal Decimal128 Double UUID BinData Timestamp RegExp MinKey MaxKey`);

// Extended JSON: { "$oid": "…" } is a value and no operator.
export const MONGO_JSON_KEYS = words(`
$oid $date $numberInt $numberLong $numberDouble $numberDecimal $uuid $binary $timestamp $regularExpression $minKey $maxKey`);

// The stages of an aggregation.
export const MONGO_STAGES = words(`
$addFields $bucket $bucketAuto $collStats $count $densify $facet $fill $geoNear $graphLookup $group $indexStats $limit $lookup $match $merge
$out $planCacheStats $project $redact $replaceRoot $replaceWith $sample $search $searchMeta $set $setWindowFields $skip $sort $sortByCount
$unionWith $unset $unwind $vectorSearch`);

// Inside a field of a filter: { year: { $gt: 2000 } }.
export const MONGO_FIELD_CONDITIONS = words(`
$all $bitsAllClear $bitsAllSet $bitsAnyClear $bitsAnySet $elemMatch $eq $exists $geoIntersects $geoWithin $gt $gte $in $lt $lte $mod $ne
$near $nearSphere $nin $not $options $regex $size $type`);

// In the place of a field: { $or: [{ … }, { … }] }.
export const MONGO_FILTER_CONDITIONS = words('$and $comment $expr $jsonSchema $nor $or $text');

export const MONGO_UPDATES = words(`
$addToSet $bit $currentDate $inc $max $min $mul $pop $pull $pullAll $push $rename $set $setOnInsert $unset`);

// In $group, $bucket and $setWindowFields.
export const MONGO_ACCUMULATORS = words(`
$addToSet $avg $bottom $bottomN $count $first $firstN $last $lastN $max $maxN $median $mergeObjects $min $minN $percentile $push $stdDevPop
$stdDevSamp $sum $top $topN`);

// Only in $setWindowFields.
export const MONGO_WINDOW_FUNCTIONS = words(`
$covariancePop $covarianceSamp $denseRank $derivative $documentNumber $expMovingAvg $integral $linearFill $locf $rank $shift`);

// In a value that a pipeline, a projection or $expr calculates.
export const MONGO_EXPRESSIONS = words(`
$abs $acos $acosh $add $allElementsTrue $and $anyElementTrue $arrayElemAt $arrayToObject $asin $asinh $atan $atan2 $atanh $avg $binarySize
$bitAnd $bitNot $bitOr $bitXor $bsonSize $ceil $cmp $concat $concatArrays $cond $convert $cos $cosh $dateAdd $dateDiff $dateFromParts
$dateFromString $dateSubtract $dateToParts $dateToString $dateTrunc $dayOfMonth $dayOfWeek $dayOfYear $degreesToRadians $divide $eq $exp
$filter $first $firstN $floor $getField $gt $gte $hour $ifNull $in $indexOfArray $indexOfBytes $indexOfCP $isArray $isNumber $isoDayOfWeek
$isoWeek $isoWeekYear $last $lastN $let $literal $ln $log $log10 $lt $lte $ltrim $map $max $maxN $median $mergeObjects $meta $millisecond
$min $minN $minute $mod $month $multiply $ne $not $objectToArray $or $percentile $pow $radiansToDegrees $rand $range $reduce $regexFind
$regexFindAll $regexMatch $replaceAll $replaceOne $reverseArray $round $rtrim $second $setDifference $setEquals $setField $setIntersection
$setIsSubset $setUnion $sin $sinh $size $slice $sortArray $split $sqrt $stdDevPop $stdDevSamp $strLenBytes $strLenCP $strcasecmp $substr
$substrBytes $substrCP $subtract $sum $switch $tan $tanh $toBool $toDate $toDecimal $toDouble $toHashedIndexKey $toInt $toLong $toLower
$toObjectId $toString $toUUID $toUpper $trim $trunc $tsIncrement $tsSecond $type $unsetField $week $year $zip`);

// Inside the value of one of the others: { $push: { tags: { $each: [ … ] } } }.
export const MONGO_PARTS = words(`
$box $caseSensitive $center $centerSphere $diacriticSensitive $each $geometry $language $maxDistance $minDistance $polygon $position $search
$slice $sort`);

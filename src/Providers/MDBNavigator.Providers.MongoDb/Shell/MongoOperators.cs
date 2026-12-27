namespace MDBNavigator.Providers.MongoDb
{
    // The names with a $ that MongoDB 8.0 knows, by the place they stand in. The hints of errors look here for the one that was meant
    // (MongoErrorHints), and the editor colours them: mongoWords.ts in the UI has the same lists (MongoWordsTests compares them).
    // The reader of commands doesn't check them: which ones there are is the server's affair, and every version has more.
    // Left out: what runs JavaScript, what only the server's own tools use, and the stages of a pipeline without a collection.
    internal static class MongoOperators
    {
        internal static readonly string[] Stages = Words("""
            $addFields $bucket $bucketAuto $collStats $count $densify $facet $fill $geoNear $graphLookup $group $indexStats $limit $lookup $match $merge
            $out $planCacheStats $project $redact $replaceRoot $replaceWith $sample $search $searchMeta $set $setWindowFields $skip $sort $sortByCount
            $unionWith $unset $unwind $vectorSearch
            """);

        // Inside a field of a filter: { year: { $gt: 2000 } }.
        internal static readonly string[] FieldConditions = Words("""
            $all $bitsAllClear $bitsAllSet $bitsAnyClear $bitsAnySet $elemMatch $eq $exists $geoIntersects $geoWithin $gt $gte $in $lt $lte $mod $ne $near
            $nearSphere $nin $not $options $regex $size $type
            """);

        // In the place of a field: { $or: [{ … }, { … }] }.
        internal static readonly string[] FilterConditions = Words("$and $comment $expr $jsonSchema $nor $or $text");

        internal static readonly string[] Updates = Words("""
            $addToSet $bit $currentDate $inc $max $min $mul $pop $pull $pullAll $push $rename $set $setOnInsert $unset
            """);

        // In $group, $bucket and $setWindowFields.
        internal static readonly string[] Accumulators = Words("""
            $addToSet $avg $bottom $bottomN $count $first $firstN $last $lastN $max $maxN $median $mergeObjects $min $minN $percentile $push $stdDevPop
            $stdDevSamp $sum $top $topN
            """);

        // Only in $setWindowFields.
        internal static readonly string[] WindowFunctions = Words("""
            $covariancePop $covarianceSamp $denseRank $derivative $documentNumber $expMovingAvg $integral $linearFill $locf $rank $shift
            """);

        // In a value that a pipeline, a projection or $expr calculates.
        internal static readonly string[] Expressions = Words("""
            $abs $acos $acosh $add $allElementsTrue $and $anyElementTrue $arrayElemAt $arrayToObject $asin $asinh $atan $atan2 $atanh $avg $binarySize
            $bitAnd $bitNot $bitOr $bitXor $bsonSize $ceil $cmp $concat $concatArrays $cond $convert $cos $cosh $dateAdd $dateDiff $dateFromParts
            $dateFromString $dateSubtract $dateToParts $dateToString $dateTrunc $dayOfMonth $dayOfWeek $dayOfYear $degreesToRadians $divide $eq $exp
            $filter $first $firstN $floor $getField $gt $gte $hour $ifNull $in $indexOfArray $indexOfBytes $indexOfCP $isArray $isNumber $isoDayOfWeek
            $isoWeek $isoWeekYear $last $lastN $let $literal $ln $log $log10 $lt $lte $ltrim $map $max $maxN $median $mergeObjects $meta $millisecond
            $min $minN $minute $mod $month $multiply $ne $not $objectToArray $or $percentile $pow $radiansToDegrees $rand $range $reduce $regexFind
            $regexFindAll $regexMatch $replaceAll $replaceOne $reverseArray $round $rtrim $second $setDifference $setEquals $setField $setIntersection
            $setIsSubset $setUnion $sin $sinh $size $slice $sortArray $split $sqrt $stdDevPop $stdDevSamp $strLenBytes $strLenCP $strcasecmp $substr
            $substrBytes $substrCP $subtract $sum $switch $tan $tanh $toBool $toDate $toDecimal $toDouble $toHashedIndexKey $toInt $toLong $toLower
            $toObjectId $toString $toUUID $toUpper $trim $trunc $tsIncrement $tsSecond $type $unsetField $week $year $zip
            """);

        // Inside the value of one of the others: { $push: { tags: { $each: [ … ] } } }.
        internal static readonly string[] Parts = Words("""
            $box $caseSensitive $center $centerSphere $diacriticSensitive $each $geometry $language $maxDistance $minDistance $polygon $position $search
            $slice $sort
            """);

        private static string[] Words(string list) => list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }
}

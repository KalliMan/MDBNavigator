#!/bin/sh
# Puts the sample files into the volume the app reads (sample-db-sqlite in docker-compose.yml), and ends. It runs at every
# "docker compose up", so the files of a newly built image replace the old ones: Docker itself fills a volume only once.
set -eu
for file in /sample/*.db; do
    target=/files/$(basename "$file")
    if ! cmp -s "$file" "$target"; then
        # Copied under a name the app doesn't list, then renamed in one step: nobody opens half a file, and a query that is
        # reading the old one goes on with it.
        cp "$file" "$target.new"
        mv "$target.new" "$target"
    fi
    echo "$target is ready."
done

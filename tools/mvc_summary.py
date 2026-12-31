#!/usr/bin/env python3
"""Static probe for MVC/3D Matroska files: tracks, codec private (avcC + mvcC),
and slice header counts for the base and dependent views."""
import sys

path = sys.argv[1]
data = open(path, 'rb').read()
print('file size', len(data))
print('has mvcC', data.find(b'mvcC'))
